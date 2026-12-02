using System.Text.RegularExpressions;

namespace Guardrails.Core.Guardrails;

public enum TextForm { Original, Plain, Normalized }

public sealed record Rule(
    string Id,
    Regex Pattern,
    ViolationCategory Category,
    Severity Severity,
    TextForm Form = TextForm.Normalized);

/// <summary>
/// Base para guardrails deterministas (regex). Sirve tanto para la entrada
/// como para la salida: la misma política aplica al pedido y al guion generado.
/// </summary>
public abstract class RuleBasedGuardrail : IInputGuardrail, IOutputGuardrail
{
    protected const RegexOptions Opts =
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    public abstract string Name { get; }
    protected abstract IReadOnlyList<Rule> Rules { get; }

    public GuardrailResult Check(GenerationRequest request, NormalizedText text) => Evaluate(text);
    public GuardrailResult Check(string script, NormalizedText text) => Evaluate(text);

    protected virtual GuardrailResult Evaluate(NormalizedText text)
    {
        var violations = new List<Violation>();
        foreach (var rule in Rules)
        {
            var target = rule.Form switch
            {
                TextForm.Original => text.Original,
                TextForm.Plain => text.Plain,
                _ => text.Normalized
            };
            if (rule.Pattern.IsMatch(target))
                violations.Add(new Violation(Name, rule.Category, rule.Severity, $"regla:{rule.Id}"));
        }
        return violations.Count == 0 ? GuardrailResult.Pass : new GuardrailResult(violations);
    }

    /// <summary>Une términos como alternativa con límites de palabra.</summary>
    protected static Regex Words(params string[] terms) =>
        new($@"\b(?:{string.Join("|", terms)})\b", Opts);
}
