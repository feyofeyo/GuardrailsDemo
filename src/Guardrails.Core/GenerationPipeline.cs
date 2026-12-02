using System.Security.Cryptography;
using System.Text;

namespace Guardrails.Core;

/// <summary>
/// Flujo completo con guardrails en capas:
///   usuario/edad → guardrails de ENTRADA → LLM → guardrails de SALIDA → TTS
/// Si cualquier capa bloquea, el flujo se detiene y nada se genera ni se cobra en GPU.
/// </summary>
public sealed class GenerationPipeline(
    IUserRepository users,
    IEnumerable<IInputGuardrail> inputGuardrails,
    IScriptGenerator generator,
    IEnumerable<IOutputGuardrail> outputGuardrails,
    ITtsEngine tts,
    IAuditLog audit,
    StrikeTracker strikes)
{
    // Mensajes genéricos a propósito: no le decimos al usuario QUÉ regla se activó,
    // para no enseñarle cómo evadirla. El detalle va al log interno con el ReferenceId.
    private const string MsgBlocked = "Tu solicitud no cumple con nuestras políticas de contenido y no puede generarse.";
    private const string MsgReview = "Tu solicitud quedó en revisión. Te avisaremos cuando esté lista.";
    private const string MsgNotAllowed = "Tu cuenta no puede generar contenido en este momento.";
    private const string MsgOk = "Tu audio está listo.";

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
        var inResults = inputGuardrails.Select(g => g.Check(request, inText)).ToList();
        var inViolations = inResults.SelectMany(r => r.Violations).ToList();
        var inResult = new GuardrailResult(inViolations);

        if (inResult.IsBlocked)
        {
            strikes.AddStrike(request.UserId);
            return Finish(request, refId, PipelineStatus.BlockedAtInput, MsgBlocked, null, inViolations);
        }
        if (inResult.NeedsReview)
            return Finish(request, refId, PipelineStatus.PendingReview, MsgReview, null, inViolations);

        // 3) LLM genera el guion
        var script = generator.Generate(request);

        // 4) Guardrails de salida: el modelo también se puede equivocar
        var outText = TextNormalizer.Normalize(script);
        var outViolations = outputGuardrails.SelectMany(g => g.Check(script, outText).Violations).ToList();
        var outResult = new GuardrailResult(outViolations);

        if (outResult.IsBlocked)
            // No es culpa del usuario: no suma strike, pero sí alerta interna.
            return Finish(request, refId, PipelineStatus.BlockedAtOutput, MsgBlocked, null, outViolations);
        if (outResult.NeedsReview)
            return Finish(request, refId, PipelineStatus.PendingReview, MsgReview, null, outViolations);

        // 5) TTS: solo llega aquí contenido que pasó ambas capas
        var audio = tts.Synthesize(script, request.VoiceId);
        return Finish(request, refId, PipelineStatus.Success, MsgOk, audio, []);
    }

    private PipelineResult Finish(GenerationRequest req, string refId, PipelineStatus status,
        string message, GeneratedAudio? audio, IReadOnlyList<Violation> violations)
    {
        audit.Record(new AuditEntry(DateTimeOffset.UtcNow, refId, req.UserId, status, Sha256(req.Prompt), violations));
        return new PipelineResult(status, refId, message, audio, violations);
    }

    private static string Sha256(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s ?? ""))).ToLowerInvariant();
}
