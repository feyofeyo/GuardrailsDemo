namespace Guardrails.Core;

/// <summary>Revisa lo que pide el usuario ANTES de llamar al LLM.</summary>
public interface IInputGuardrail
{
    string Name { get; }
    GuardrailResult Check(GenerationRequest request, NormalizedText text);
}

/// <summary>Revisa el guion que generó el LLM ANTES de mandarlo a TTS.</summary>
public interface IOutputGuardrail
{
    string Name { get; }
    GuardrailResult Check(string script, NormalizedText text);
}

/// <summary>
/// Clasificador de moderación. En producción: Llama Guard (self-hosted),
/// OpenAI Moderation, Azure AI Content Safety, etc.
/// </summary>
public interface IModerationClassifier
{
    /// <summary>Score 0..1 por categoría.</summary>
    IReadOnlyDictionary<ViolationCategory, double> Classify(string text);
}

/// <summary>Genera el guion a partir del pedido (LLM).</summary>
public interface IScriptGenerator
{
    string Generate(GenerationRequest request);
}

/// <summary>Convierte texto a audio (modelo TTS).</summary>
public interface ITtsEngine
{
    GeneratedAudio Synthesize(string script, string voiceId);
}

public interface IUserRepository
{
    UserAccount? Find(string userId);
}

public interface IAuditLog
{
    void Record(AuditEntry entry);
    IReadOnlyList<AuditEntry> Entries { get; }
}

public sealed record AuditEntry(
    DateTimeOffset Timestamp,
    string ReferenceId,
    string UserId,
    PipelineStatus Status,
    string PromptSha256, // Guardamos hash, no el texto íntimo del usuario.
    IReadOnlyList<Violation> Violations,
    string? Reviewer = null); // Quién aprobó/rechazó, si la entrada viene de una revisión humana.
