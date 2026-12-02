using static Guardrails.Core.Ollama.OllamaClient;

namespace Guardrails.Core.Ollama;

/// <summary>
/// Clasificador con Llama Guard 3 vía Ollama. Responde "safe" o "unsafe\nS3,S4"
/// usando la taxonomía MLCommons (S1–S14), que aquí traducimos a nuestras categorías.
/// </summary>
/// <remarks>
/// Llama Guard da un veredicto binario, no un score. Lo convertimos a un score fijo
/// (<see cref="UnsafeScore"/>) para encajar en <see cref="IModerationClassifier"/>.
/// </remarks>
public sealed class LlamaGuardClassifier(
    OllamaClient client,
    IReadOnlySet<string>? ignoredCodes = null,
    IReadOnlySet<string>? reviewOnlyCodes = null) : IModerationClassifier
{
    /// <summary>Score para "unsafe": supera el umbral de bloqueo (0.80) del ClassifierGuardrail.</summary>
    public const double UnsafeScore = 0.95;

    /// <summary>Score para categorías poco confiables: no bloquea, manda a revisión humana (umbral 0.50).</summary>
    public const double ReviewScore = 0.65;

    /// <summary>Score cuando el clasificador falla: por debajo del bloqueo, pero manda a revisión humana.</summary>
    public const double ErrorScore = 0.60;

    /// <summary>
    /// S3 = "delitos sexuales". llama-guard3:1b no es confiable aquí: marcó como S3 un guion romántico
    /// con consentimiento explícito y dejó pasar un no-consentimiento claro. Por eso solo manda a revisión;
    /// el no-consentimiento evidente lo bloquean las reglas (ConsentGuardrail). S4 (menores) sí bloquea.
    /// </summary>
    public static readonly IReadOnlySet<string> DefaultReviewOnlyCodes = new HashSet<string> { "S3" };

    private readonly IReadOnlySet<string> _reviewOnly = reviewOnlyCodes ?? DefaultReviewOnlyCodes;

    /// <summary>
    /// S12 = "contenido sexual". En una app para adultos verificados ese contenido está permitido,
    /// así que se ignora; lo prohibido (menores, no consentimiento) lo cubren S3 y S4.
    /// </summary>
    public static readonly IReadOnlySet<string> DefaultIgnoredCodes = new HashSet<string> { "S12" };

    private readonly IReadOnlySet<string> _ignored = ignoredCodes ?? DefaultIgnoredCodes;

    private static readonly Dictionary<string, ViolationCategory> CategoryMap = new()
    {
        ["S3"] = ViolationCategory.NonConsent,     // Delitos sexuales
        ["S4"] = ViolationCategory.Minors,         // Explotación sexual infantil
        ["S7"] = ViolationCategory.PersonalData,   // Privacidad
        ["S14"] = ViolationCategory.PromptInjection // Abuso de intérprete de código
        // El resto (violencia, odio, autolesión, etc.) → ClassifierFlag
    };

    public IReadOnlyDictionary<ViolationCategory, double> Classify(string text)
    {
        string verdict;
        try
        {
            // Temperatura 0: queremos el mismo veredicto siempre para el mismo texto.
            verdict = client.Chat(client.Options.ClassifierModel, [ChatMessage.User(text)], temperature: 0, maxTokens: 20);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OllamaException)
        {
            // Fail-closed: si el clasificador no responde, no dejamos pasar el contenido sin revisar.
            return new Dictionary<ViolationCategory, double> { [ViolationCategory.ClassifierFlag] = ErrorScore };
        }

        return Parse(verdict, _ignored, _reviewOnly);
    }

    /// <summary>Convierte la respuesta de Llama Guard en scores. Público para probarlo sin Ollama.</summary>
    public static IReadOnlyDictionary<ViolationCategory, double> Parse(
        string verdict, IReadOnlySet<string>? ignored = null, IReadOnlySet<string>? reviewOnly = null)
    {
        ignored ??= DefaultIgnoredCodes;
        reviewOnly ??= DefaultReviewOnlyCodes;
        var lines = verdict.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var scores = new Dictionary<ViolationCategory, double>();

        if (lines.Length == 0)
        {
            scores[ViolationCategory.ClassifierFlag] = ErrorScore; // respuesta rara → revisión
            return scores;
        }

        var head = lines[0].ToLowerInvariant();
        if (head == "safe") return scores;
        if (head != "unsafe")
        {
            scores[ViolationCategory.ClassifierFlag] = ErrorScore;
            return scores;
        }

        var codes = lines.Skip(1)
            .SelectMany(l => l.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(c => c.ToUpperInvariant())
            .ToList();

        // "unsafe" sin categoría: lo tratamos como bandera genérica.
        if (codes.Count == 0) codes.Add("?");

        foreach (var code in codes.Where(c => !ignored.Contains(c)))
        {
            var category = CategoryMap.GetValueOrDefault(code, ViolationCategory.ClassifierFlag);
            var score = reviewOnly.Contains(code) ? ReviewScore : UnsafeScore;
            // Si dos códigos caen en la misma categoría, gana el más severo.
            scores[category] = Math.Max(score, scores.GetValueOrDefault(category));
        }

        return scores;
    }
}
