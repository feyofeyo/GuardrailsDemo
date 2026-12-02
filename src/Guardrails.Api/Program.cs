using Guardrails.Core;
using Guardrails.Core.Ollama;

var builder = WebApplication.CreateBuilder(args);

// Nombres protegidos (celebridades, etc.) desde configuración
var protectedNames = builder.Configuration.GetSection("Guardrails:ProtectedNames").Get<string[]>() ?? [];

builder.Services.AddSingleton<IAuditLog, Guardrails.Core.Simulated.InMemoryAuditLog>();
builder.Services.AddSingleton<StrikeTracker>(_ => new StrikeTracker());

// LLM: "Simulated" (por defecto, sin dependencias) u "Ollama" (modelos reales en local)
var llmMode = builder.Configuration["Llm:Mode"] ?? "Simulated";
OllamaClient? ollama = null;
if (llmMode.Equals("Ollama", StringComparison.OrdinalIgnoreCase))
{
    var ollamaOptions = builder.Configuration.GetSection("Llm:Ollama").Get<OllamaOptions>() ?? new OllamaOptions();
    ollama = new OllamaClient(ollamaOptions);
}

builder.Services.AddSingleton(sp => PipelineFactory.Create(
    protectedNames,
    generator: ollama is null ? null : new OllamaScriptGenerator(ollama),
    audit: sp.GetRequiredService<IAuditLog>(),
    strikes: sp.GetRequiredService<StrikeTracker>(),
    moderation: ollama is null ? null : new LlamaGuardClassifier(ollama)));

var app = builder.Build();

if (ollama is not null)
{
    foreach (var model in new[] { ollama.Options.GeneratorModel, ollama.Options.ClassifierModel })
        if (!ollama.HasModel(model))
            app.Logger.LogWarning("Ollama no responde en {Url} o falta el modelo {Model}. Ejecuta: ollama pull {Model}",
                ollama.Options.BaseUrl, model, model);
    app.Logger.LogInformation("LLM real: generador={Gen}, clasificador={Cls}",
        ollama.Options.GeneratorModel, ollama.Options.ClassifierModel);
}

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
