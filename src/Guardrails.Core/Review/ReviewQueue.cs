namespace Guardrails.Core.Review;

/// <summary>En qué capa se detuvo el pedido. Define qué pasa al aprobarlo.</summary>
public enum ReviewStage
{
    /// <summary>Se detuvo antes del LLM: todavía no hay guion.</summary>
    Input,
    /// <summary>Se detuvo después del LLM: el guion ya existe y es lo que se revisa.</summary>
    Output
}

public enum ReviewStatus
{
    Pending,
    /// <summary>Un revisor lo tomó y se está procesando (evita que dos revisores lo aprueben a la vez).</summary>
    InProgress,
    Approved,
    Rejected
}

/// <summary>
/// Pedido en espera de revisión humana. A diferencia de la auditoría, aquí SÍ se guarda el texto:
/// el revisor necesita leerlo. En producción: cifrado, acceso solo para revisores, y se borra
/// al decidir (ver <see cref="Redacted"/>).
/// </summary>
public sealed record ReviewItem(
    string ReferenceId,
    GenerationRequest Request,
    ReviewStage Stage,
    string? Script,
    IReadOnlyList<Violation> Violations,
    DateTimeOffset CreatedAt)
{
    public ReviewStatus Status { get; init; } = ReviewStatus.Pending;
    public string? Reviewer { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }
    public GeneratedAudio? Audio { get; init; }

    /// <summary>Resultado final cuando ya se decidió (puede ser BlockedAtOutput si al aprobar la entrada, el guion no pasó).</summary>
    public PipelineStatus? FinalStatus { get; init; }

    public const string RedactedText = "[eliminado tras la revisión]";

    /// <summary>Copia sin el texto íntimo: lo que queda guardado después de decidir.</summary>
    public ReviewItem Redacted() => this with
    {
        Request = Request with { Prompt = RedactedText },
        Script = Script is null ? null : RedactedText
    };
}

/// <summary>Cola de revisión humana. En producción: tabla SQL con cifrado del texto.</summary>
public interface IReviewQueue
{
    void Add(ReviewItem item);
    ReviewItem? Find(string referenceId);
    IReadOnlyList<ReviewItem> Pending();

    /// <summary>
    /// Pasa el ítem de Pending a InProgress de forma atómica. Devuelve null si no existe;
    /// si ya lo tomó otro revisor o ya se decidió, devuelve el ítem sin cambiarlo.
    /// </summary>
    ReviewItem? TryClaim(string referenceId, out bool claimed);

    void Update(ReviewItem item);
}

public sealed class InMemoryReviewQueue : IReviewQueue
{
    private readonly Dictionary<string, ReviewItem> _items = new();
    private readonly Lock _lock = new();

    public void Add(ReviewItem item)
    {
        lock (_lock) _items[item.ReferenceId] = item;
    }

    public ReviewItem? Find(string referenceId)
    {
        lock (_lock) return _items.GetValueOrDefault(referenceId);
    }

    public IReadOnlyList<ReviewItem> Pending()
    {
        lock (_lock)
            return _items.Values.Where(i => i.Status == ReviewStatus.Pending).OrderBy(i => i.CreatedAt).ToList();
    }

    public ReviewItem? TryClaim(string referenceId, out bool claimed)
    {
        lock (_lock)
        {
            claimed = false;
            if (!_items.TryGetValue(referenceId, out var item)) return null;
            if (item.Status != ReviewStatus.Pending) return item;

            claimed = true;
            return _items[referenceId] = item with { Status = ReviewStatus.InProgress };
        }
    }

    public void Update(ReviewItem item)
    {
        lock (_lock) _items[item.ReferenceId] = item;
    }
}

public enum ReviewError
{
    NotFound,
    AlreadyDecided
}

public sealed class ReviewException(ReviewError error, string referenceId)
    : Exception($"Revisión {referenceId}: {error}")
{
    public ReviewError Error => error;
}
