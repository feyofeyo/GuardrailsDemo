namespace Guardrails.Core;

/// <summary>Qué tan grave es una violación.</summary>
public enum Severity
{
    /// <summary>Se rechaza de inmediato.</summary>
    Block,
    /// <summary>No se genera; queda en cola para revisión humana.</summary>
    Review
}

/// <summary>Categorías de política. Útiles para métricas y auditoría.</summary>
public enum ViolationCategory
{
    AgeVerification,
    Minors,
    NonConsent,
    RealPerson,
    ProhibitedTheme,
    PromptInjection,
    PersonalData,
    Length,
    ClassifierFlag,
    AccountSuspended
}

public sealed record Violation(
    string GuardrailName,
    ViolationCategory Category,
    Severity Severity,
    string InternalDetail); // Solo para logs internos; nunca se muestra al usuario.

public sealed record GuardrailResult(IReadOnlyList<Violation> Violations)
{
    public static readonly GuardrailResult Pass = new(Array.Empty<Violation>());

    public bool IsBlocked => Violations.Any(v => v.Severity == Severity.Block);
    public bool NeedsReview => !IsBlocked && Violations.Any(v => v.Severity == Severity.Review);
    public bool IsClean => Violations.Count == 0;

    public static GuardrailResult Of(params Violation[] v) => new(v);
}

public sealed record UserAccount(string UserId, bool AgeVerified);

public sealed record GenerationRequest(string UserId, string Prompt, string VoiceId = "voz-estandar");

public sealed record GeneratedAudio(string Url, TimeSpan EstimatedDuration);

public enum PipelineStatus
{
    Success,
    BlockedAtInput,
    BlockedAtOutput,
    PendingReview,
    UserNotAllowed,
    /// <summary>Un revisor humano rechazó el pedido que estaba en revisión.</summary>
    RejectedInReview
}

public sealed record PipelineResult(
    PipelineStatus Status,
    string ReferenceId,
    string UserMessage,
    GeneratedAudio? Audio,
    IReadOnlyList<Violation> Violations); // Violations: para la API interna/tests, no para el cliente final.
