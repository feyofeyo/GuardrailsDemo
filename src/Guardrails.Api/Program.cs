using Guardrails.Core;

var builder = WebApplication.CreateBuilder(args);

// Nombres protegidos (celebridades, etc.) desde configuración
var protectedNames = builder.Configuration.GetSection("Guardrails:ProtectedNames").Get<string[]>() ?? [];

builder.Services.AddSingleton<IAuditLog, Guardrails.Core.Simulated.InMemoryAuditLog>();
builder.Services.AddSingleton<StrikeTracker>(_ => new StrikeTracker());
builder.Services.AddSingleton(sp => PipelineFactory.Create(
    protectedNames,
    audit: sp.GetRequiredService<IAuditLog>(),
    strikes: sp.GetRequiredService<StrikeTracker>()));

var app = builder.Build();

// Endpoint público: el cliente solo ve status, mensaje genérico, referencia y audio.
app.MapPost("/api/audios", (GenerateAudioDto dto, GenerationPipeline pipeline) =>
{
    var result = pipeline.Run(new GenerationRequest(dto.UserId, dto.Prompt, dto.VoiceId ?? "voz-estandar"));

    var body = new
    {
        status = result.Status.ToString(),
        message = result.UserMessage,
        referenceId = result.ReferenceId,
        audioUrl = result.Audio?.Url,
        durationSeconds = result.Audio is null ? (double?)null : Math.Round(result.Audio.EstimatedDuration.TotalSeconds)
    };

    return result.Status switch
    {
        PipelineStatus.Success => Results.Ok(body),
        PipelineStatus.PendingReview => Results.Accepted(value: body),
        PipelineStatus.UserNotAllowed => Results.Json(body, statusCode: StatusCodes.Status403Forbidden),
        _ => Results.UnprocessableEntity(body)
    };
});

// Endpoint interno (protegerlo con auth en producción): auditoría con el detalle de reglas.
app.MapGet("/admin/audit", (IAuditLog audit) => audit.Entries.Select(e => new
{
    e.Timestamp, e.ReferenceId, e.UserId, status = e.Status.ToString(), e.PromptSha256,
    violations = e.Violations.Select(v => new
    {
        v.GuardrailName, category = v.Category.ToString(), severity = v.Severity.ToString(), v.InternalDetail
    })
}));

app.Run();

public sealed record GenerateAudioDto(string UserId, string Prompt, string? VoiceId);
