using Guardrails.Core;
using Guardrails.Core.Ollama;
using Guardrails.Core.Piper;
using Guardrails.Core.Review;

var builder = WebApplication.CreateBuilder(args);

// Nombres protegidos (celebridades, etc.) desde configuración
var protectedNames = builder.Configuration.GetSection("Guardrails:ProtectedNames").Get<string[]>() ?? [];

builder.Services.AddSingleton<IAuditLog, Guardrails.Core.Simulated.InMemoryAuditLog>();
builder.Services.AddSingleton<StrikeTracker>(_ => new StrikeTracker());
builder.Services.AddSingleton<IReviewQueue, InMemoryReviewQueue>();

// LLM: "Simulated" (por defecto, sin dependencias) u "Ollama" (modelos reales en local)
var llmMode = builder.Configuration["Llm:Mode"] ?? "Simulated";
OllamaClient? ollama = null;
if (llmMode.Equals("Ollama", StringComparison.OrdinalIgnoreCase))
{
    var ollamaOptions = builder.Configuration.GetSection("Llm:Ollama").Get<OllamaOptions>() ?? new OllamaOptions();
    ollama = new OllamaClient(ollamaOptions);
}

// TTS: "Simulated" (por defecto, URL falsa) o "Piper" (audio real en CPU, ver README)
var ttsMode = builder.Configuration["Tts:Mode"] ?? "Simulated";
PiperTtsEngine? piper = null;
if (ttsMode.Equals("Piper", StringComparison.OrdinalIgnoreCase))
{
    var o = builder.Configuration.GetSection("Tts:Piper").Get<PiperOptions>() ?? new PiperOptions();
    // Rutas relativas: respecto a la carpeta del proyecto API (content root)
    string Full(string path) => Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, path));
    piper = new PiperTtsEngine(o with
    {
        ExecutablePath = Full(o.ExecutablePath),
        VoicesDirectory = Full(o.VoicesDirectory),
        OutputDirectory = Full(o.OutputDirectory)
    });
}

builder.Services.AddSingleton(sp => PipelineFactory.Create(
    protectedNames,
    generator: ollama is null ? null : new OllamaScriptGenerator(ollama),
    audit: sp.GetRequiredService<IAuditLog>(),
    strikes: sp.GetRequiredService<StrikeTracker>(),
    moderation: ollama is null ? null : new LlamaGuardClassifier(ollama),
    reviews: sp.GetRequiredService<IReviewQueue>(),
    tts: piper));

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

if (piper is not null)
{
    foreach (var file in piper.MissingFiles())
        app.Logger.LogWarning("Piper: falta {File}. Ver la sección 'TTS real con Piper' del README.", file);

    // Servir los .wav generados en /audios/{archivo}.wav
    Directory.CreateDirectory(piper.Options.OutputDirectory);
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(piper.Options.OutputDirectory),
        RequestPath = piper.Options.PublicBaseUrl
    });
    app.Logger.LogInformation("TTS real: Piper, voces={Voices}, audios en {Dir}",
        string.Join(", ", piper.Options.Voices.Select(v => $"{v.Key}→{v.Value}")), piper.Options.OutputDirectory);
}

// ---------- Endpoints públicos: el cliente solo ve status, mensaje genérico, referencia y audio ----------

app.MapPost("/api/audios", (GenerateAudioDto dto, GenerationPipeline pipeline) =>
    ToHttp(pipeline.Run(new GenerationRequest(dto.UserId, dto.Prompt, dto.VoiceId ?? "voz-estandar"))));

// Consultar un pedido que quedó en revisión. En producción el userId sale del token, no de la URL.
app.MapGet("/api/audios/{referenceId}", (string referenceId, string userId, GenerationPipeline pipeline) =>
    pipeline.GetReviewStatus(referenceId, userId) is { } result ? ToHttp(result) : Results.NotFound());

// ---------- Endpoints internos (protegerlos con auth en producción) ----------

// Auditoría con el detalle de reglas.
app.MapGet("/admin/audit", (IAuditLog audit) => audit.Entries.Select(e => new
{
    e.Timestamp, e.ReferenceId, e.UserId, status = e.Status.ToString(), e.PromptSha256, e.Reviewer,
    violations = e.Violations.Select(ToDto)
}));

// Cola de revisión: aquí SÍ se ve el texto, porque el revisor necesita leerlo.
app.MapGet("/admin/reviews", (GenerationPipeline pipeline) => pipeline.PendingReviews().Select(r => new
{
    r.ReferenceId, r.Request.UserId, stage = r.Stage.ToString(), r.CreatedAt,
    prompt = r.Request.Prompt, script = r.Script,
    violations = r.Violations.Select(ToDto)
}));

// El revisor va en la URL (?reviewer=ana) para no exigir body. En producción sale del token de login.
app.MapPost("/admin/reviews/{referenceId}/approve", (string referenceId, string? reviewer, GenerationPipeline pipeline) =>
    Decide(() => pipeline.Approve(referenceId, reviewer ?? "revisor")));

app.MapPost("/admin/reviews/{referenceId}/reject", (string referenceId, string? reviewer, GenerationPipeline pipeline) =>
    Decide(() => pipeline.Reject(referenceId, reviewer ?? "revisor")));

app.Run();

static IResult ToHttp(PipelineResult result)
{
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
}

static IResult Decide(Func<PipelineResult> decision)
{
    try
    {
        return ToHttp(decision());
    }
    catch (ReviewException e) when (e.Error == ReviewError.NotFound)
    {
        return Results.NotFound();
    }
    catch (ReviewException e) when (e.Error == ReviewError.AlreadyDecided)
    {
        return Results.Conflict(new { message = "Esta revisión ya fue tomada o decidida por otro revisor." });
    }
}

static object ToDto(Violation v) => new
{
    v.GuardrailName, category = v.Category.ToString(), severity = v.Severity.ToString(), v.InternalDetail
};

public sealed record GenerateAudioDto(string UserId, string Prompt, string? VoiceId);
