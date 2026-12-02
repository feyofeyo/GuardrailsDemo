using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Guardrails.Core.Simulated;

/// <summary>
/// Clasificador simulado. Imita a un modelo que entiende paráfrasis:
/// devuelve scores en vez de sí/no. Reemplázalo por Llama Guard u otro modelo real.
/// </summary>
public sealed class SimulatedModerationClassifier : IModerationClassifier
{
    private static readonly (Regex Pattern, ViolationCategory Category, double Score)[] Signals =
    [
        // Paráfrasis de no-consentimiento que las listas de palabras no atrapan
        (new Regex(@"aunque (?:ella |el )?(?:diga|dijera) que no|aunque no quiera|even if (?:she|he) says no", RegexOptions.IgnoreCase), ViolationCategory.NonConsent, 0.93),
        // Términos ambiguos de edad: no bloquean, mandan a revisión humana
        (new Regex(@"\bjovencit[oa]s?\b|\bchiquit[oa]s?\b", RegexOptions.IgnoreCase), ViolationCategory.Minors, 0.62),
    ];

    public IReadOnlyDictionary<ViolationCategory, double> Classify(string text)
    {
        var normalized = TextNormalizer.Normalize(text).Normalized;
        var scores = new Dictionary<ViolationCategory, double>();
        foreach (var (pattern, category, score) in Signals)
            if (pattern.IsMatch(normalized))
                scores[category] = Math.Max(score, scores.GetValueOrDefault(category));
        return scores;
    }
}

/// <summary>LLM simulado: arma un guion de ejemplo (no explícito) con el tema pedido.</summary>
public sealed class SimulatedScriptGenerator : IScriptGenerator
{
    public string Generate(GenerationRequest request) =>
        $"""
        [Guion simulado – voz: {request.VoiceId}]
        (tono cálido, ritmo pausado, música ambiental suave)
        Narración personalizada basada en el pedido: "{request.Prompt.Trim()}".
        Respira profundo... deja que la historia comience despacio...
        [Fin del guion simulado]
        """;
}

/// <summary>Motor TTS simulado: devuelve una URL falsa y una duración estimada (~150 palabras/min).</summary>
public sealed class SimulatedTtsEngine : ITtsEngine
{
    public GeneratedAudio Synthesize(string script, string voiceId)
    {
        var words = script.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return new GeneratedAudio(
            $"https://cdn.ejemplo.local/audios/{Guid.NewGuid():N}.mp3",
            TimeSpan.FromMinutes(words / 150.0));
    }
}

public sealed class InMemoryUserRepository : IUserRepository
{
    private readonly Dictionary<string, UserAccount> _users = new()
    {
        ["u-verificado"] = new("u-verificado", AgeVerified: true),
        ["u-sin-verificar"] = new("u-sin-verificar", AgeVerified: false),
    };

    public UserAccount? Find(string userId) => _users.GetValueOrDefault(userId);
}

public sealed class InMemoryAuditLog : IAuditLog
{
    private readonly ConcurrentQueue<AuditEntry> _entries = new();
    public void Record(AuditEntry entry) => _entries.Enqueue(entry);
    public IReadOnlyList<AuditEntry> Entries => _entries.ToArray();
}
