namespace Guardrails.Core.Guardrails;

/// <summary>
/// Capa semántica: pregunta a un modelo clasificador. Atrapa lo que las regex
/// no ven (paráfrasis, eufemismos, contexto). Umbral alto = bloqueo, medio = revisión.
/// </summary>
public sealed class ClassifierGuardrail(
    IModerationClassifier classifier,
    double blockThreshold = 0.80,
    double reviewThreshold = 0.50) : IInputGuardrail, IOutputGuardrail
{
    public string Name => "Clasificador";

    public GuardrailResult Check(GenerationRequest request, NormalizedText text) => Evaluate(text.Original);
    public GuardrailResult Check(string script, NormalizedText text) => Evaluate(text.Original);

    private GuardrailResult Evaluate(string text)
    {
        var violations = new List<Violation>();
        foreach (var (category, score) in classifier.Classify(text))
        {
            if (score >= blockThreshold)
                violations.Add(new(Name, category, Severity.Block, $"score={score:F2}"));
            else if (score >= reviewThreshold)
                violations.Add(new(Name, category, Severity.Review, $"score={score:F2}"));
        }
        return violations.Count == 0 ? GuardrailResult.Pass : new GuardrailResult(violations);
    }
}
