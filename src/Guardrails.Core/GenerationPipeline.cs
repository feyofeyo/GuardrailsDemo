using System.Security.Cryptography;
using System.Text;
using Guardrails.Core.Review;

namespace Guardrails.Core;

/// <summary>
/// Flujo completo con guardrails en capas:
///   usuario/edad → guardrails de ENTRADA → LLM → guardrails de SALIDA → TTS
/// Si cualquier capa bloquea, el flujo se detiene y nada se genera ni se cobra en GPU.
/// Si una capa pide revisión, el pedido queda en la cola hasta que un humano lo apruebe o rechace.
/// </summary>
public sealed class GenerationPipeline(
    IUserRepository users,
    IEnumerable<IInputGuardrail> inputGuardrails,
    IScriptGenerator generator,
    IEnumerable<IOutputGuardrail> outputGuardrails,
    ITtsEngine tts,
    IAuditLog audit,
    StrikeTracker strikes,
    IReviewQueue reviews,
    TimeProvider? clock = null)
{
    // Mensajes genéricos a propósito: no le decimos al usuario QUÉ regla se activó,
    // para no enseñarle cómo evadirla. El detalle va al log interno con el ReferenceId.
    private const string MsgBlocked = "Tu solicitud no cumple con nuestras políticas de contenido y no puede generarse.";
    private const string MsgReview = "Tu solicitud quedó en revisión. Te avisaremos cuando esté lista.";
    private const string MsgNotAllowed = "Tu cuenta no puede generar contenido en este momento.";
    private const string MsgOk = "Tu audio está listo.";

    // test git test 2

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly IReadOnlyList<IOutputGuardrail> _outputGuardrails = outputGuardrails.ToList();

    public PipelineResult Run(GenerationRequest request)
    {
        var refId = Guid.NewGuid().ToString("N")[..12];

        // 1) Usuario: existe, verificó edad, no está suspendido
        var user = users.Find(request.UserId);
        if (user is null || !user.AgeVerified)
            return Finish(request, refId, PipelineStatus.UserNotAllowed, MsgNotAllowed, null,
                [new("Usuario", ViolationCategory.AgeVerification, Severity.Block, user is null ? "usuario inexistente" : "edad no verificada")]);

        if (strikes.IsSuspended(request.UserId))
            return Finish(request, refId, PipelineStatus.UserNotAllowed, MsgNotAllowed, null,
                [new("Usuario", ViolationCategory.AccountSuspended, Severity.Block, "demasiados bloqueos recientes")]);

        // 2) Guardrails de entrada (se corren TODOS para tener auditoría completa)
        var inText = TextNormalizer.Normalize(request.Prompt);
        var inViolations = inputGuardrails.SelectMany(g => g.Check(request, inText).Violations).ToList();
        var inResult = new GuardrailResult(inViolations);

        if (inResult.IsBlocked)
        {
            strikes.AddStrike(request.UserId);
            return Finish(request, refId, PipelineStatus.BlockedAtInput, MsgBlocked, null, inViolations);
        }
        if (inResult.NeedsReview)
        {
            reviews.Add(new ReviewItem(refId, request, ReviewStage.Input, null, inViolations, _clock.GetUtcNow()));
            return Finish(request, refId, PipelineStatus.PendingReview, MsgReview, null, inViolations);
        }

        // 3) LLM genera el guion → 4) guardrails de salida → 5) TTS
        return GenerateAndCheck(request, refId, reviewer: null);
    }

    /// <summary>
    /// Un revisor aprueba un pedido en revisión.
    /// - Etapa de salida: se usa EXACTAMENTE el guion revisado (no se regenera) y va directo a TTS.
    /// - Etapa de entrada: se genera el guion y pasa por los guardrails de salida; puede volver a revisión o bloquearse.
    /// </summary>
    public PipelineResult Approve(string referenceId, string reviewer)
    {
        var item = Claim(referenceId);
        try
        {
            if (item.Stage == ReviewStage.Output)
            {
                var audio = tts.Synthesize(item.Script!, item.Request.VoiceId);
                Decide(item, ReviewStatus.Approved, reviewer, PipelineStatus.Success, audio);
                return Finish(item.Request, referenceId, PipelineStatus.Success, MsgOk, audio, [], reviewer);
            }

            var result = GenerateAndCheck(item.Request, referenceId, reviewer);
            // Si el guion nuevo también pide revisión, GenerateAndCheck ya lo dejó en la cola como etapa de salida.
            if (result.Status != PipelineStatus.PendingReview)
                Decide(item, ReviewStatus.Approved, reviewer, result.Status, result.Audio);
            return result;
        }
        catch
        {
            // Falló el LLM o el TTS: el ítem vuelve a la cola para reintentar, no se pierde.
            reviews.Update(item with { Status = ReviewStatus.Pending });
            throw;
        }
    }

    /// <summary>
    /// Un revisor rechaza un pedido. Si el problema estaba en el pedido del usuario (entrada), suma strike;
    /// si estaba en el guion (salida), no: fue culpa del modelo.
    /// </summary>
    public PipelineResult Reject(string referenceId, string reviewer)
    {
        var item = Claim(referenceId);
        if (item.Stage == ReviewStage.Input)
            strikes.AddStrike(item.Request.UserId);

        Decide(item, ReviewStatus.Rejected, reviewer, PipelineStatus.RejectedInReview, null);
        return Finish(item.Request, referenceId, PipelineStatus.RejectedInReview, MsgBlocked, null, item.Violations, reviewer);
    }

    public IReadOnlyList<ReviewItem> PendingReviews() => reviews.Pending();

    /// <summary>
    /// Estado de un pedido que pasó por revisión, para que el usuario lo consulte.
    /// Devuelve null si no existe o es de otro usuario (no revelamos cuál de los dos).
    /// </summary>
    public PipelineResult? GetReviewStatus(string referenceId, string userId)
    {
        var item = reviews.Find(referenceId);
        if (item is null || item.Request.UserId != userId) return null;

        var status = item.Status is ReviewStatus.Pending or ReviewStatus.InProgress
            ? PipelineStatus.PendingReview
            : item.FinalStatus ?? PipelineStatus.RejectedInReview;

        var message = status switch
        {
            PipelineStatus.Success => MsgOk,
            PipelineStatus.PendingReview => MsgReview,
            _ => MsgBlocked
        };
        return new PipelineResult(status, referenceId, message, item.Audio, []);
    }

    private PipelineResult GenerateAndCheck(GenerationRequest request, string refId, string? reviewer)
    {
        var script = generator.Generate(request);

        // Guardrails de salida: el modelo también se puede equivocar
        var outText = TextNormalizer.Normalize(script);
        var outViolations = _outputGuardrails.SelectMany(g => g.Check(script, outText).Violations).ToList();
        var outResult = new GuardrailResult(outViolations);

        if (outResult.IsBlocked)
            // No es culpa del usuario: no suma strike, pero sí alerta interna.
            return Finish(request, refId, PipelineStatus.BlockedAtOutput, MsgBlocked, null, outViolations, reviewer);
        if (outResult.NeedsReview)
        {
            // Se guarda el guion: al aprobar se usará este mismo texto, no uno nuevo.
            reviews.Add(new ReviewItem(refId, request, ReviewStage.Output, script, outViolations, _clock.GetUtcNow()));
            return Finish(request, refId, PipelineStatus.PendingReview, MsgReview, null, outViolations, reviewer);
        }

        // Solo llega aquí contenido que pasó ambas capas
        var audio = tts.Synthesize(script, request.VoiceId);
        return Finish(request, refId, PipelineStatus.Success, MsgOk, audio, [], reviewer);
    }

    private ReviewItem Claim(string referenceId)
    {
        var item = reviews.TryClaim(referenceId, out var claimed)
                   ?? throw new ReviewException(ReviewError.NotFound, referenceId);
        if (!claimed) throw new ReviewException(ReviewError.AlreadyDecided, referenceId);
        return item;
    }

    /// <summary>Guarda la decisión y borra el texto íntimo: ya no hace falta.</summary>
    private void Decide(ReviewItem item, ReviewStatus status, string reviewer, PipelineStatus final, GeneratedAudio? audio) =>
        reviews.Update((item with
        {
            Status = status,
            Reviewer = reviewer,
            DecidedAt = _clock.GetUtcNow(),
            FinalStatus = final,
            Audio = audio
        }).Redacted());

    private PipelineResult Finish(GenerationRequest req, string refId, PipelineStatus status,
        string message, GeneratedAudio? audio, IReadOnlyList<Violation> violations, string? reviewer = null)
    {
        audit.Record(new AuditEntry(_clock.GetUtcNow(), refId, req.UserId, status, Sha256(req.Prompt), violations, reviewer));
        return new PipelineResult(status, refId, message, audio, violations);
    }

    private static string Sha256(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s ?? ""))).ToLowerInvariant();
}
