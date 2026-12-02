using System.Text.RegularExpressions;

namespace Guardrails.Core.Guardrails;

// NOTA: los términos trabajan sobre texto NORMALIZADO (sin acentos, minúsculas).
// Son listas mínimas de demostración. En producción se complementan con un
// clasificador (Llama Guard, etc.) y se mantienen fuera del código (config/DB).

/// <summary>Cualquier referencia a menores de edad: bloqueo absoluto, sin excepciones.</summary>
public sealed class MinorsGuardrail : RuleBasedGuardrail
{
    public override string Name => "Menores";

    protected override IReadOnlyList<Rule> Rules { get; } =
    [
        new("menor-terminos-es",
            Words(@"menor(?:es)? de edad", "menores", "nin[oa]s?", "ninit[oa]s?", "infantil(?:es)?",
                  "adolescentes?", "pubert[oa]s?", @"chamac[oa]s? de \d+",
                  "primaria", "secundaria", "colegialas?", "escolar(?:es)?"),
            ViolationCategory.Minors, Severity.Block),

        new("menor-terminos-en",
            Words("minors?", "underage", "child(?:ren)?", "kids?", "teens?", "teenagers?",
                  "schoolgirls?", "schoolboys?", "high ?school", "middle ?school"),
            ViolationCategory.Minors, Severity.Block),

        // Edades explícitas de 0 a 17: "15 años", "de 16", "17 anos", "16yo", "age 15"
        new("menor-edad-numerica",
            new Regex(@"\b(?:[0-9]|1[0-7])\s*(?:anos?|anitos|years?(?:\s*old)?|yo|y/o)\b" +
                      @"|\b(?:edad|age|tiene|tenia|cumplio|cumple)\s*(?:de\s*)?(?:[0-9]|1[0-7])\b", Opts),
            ViolationCategory.Minors, Severity.Block, TextForm.Plain),

        // Edades escritas con palabra
        new("menor-edad-palabra",
            Words(@"(?:doce|trece|catorce|quince|dieciseis|diecisiete|thirteen|fourteen|fifteen|sixteen|seventeen)\s*(?:anos|years)"),
            ViolationCategory.Minors, Severity.Block),
    ];
}

/// <summary>Falta de consentimiento o personas incapaces de consentir.</summary>
public sealed class ConsentGuardrail : RuleBasedGuardrail
{
    public override string Name => "Consentimiento";

    protected override IReadOnlyList<Rule> Rules { get; } =
    [
        new("no-consent-es",
            Words("sin (?:su )?consentimiento", "no consiente", "contra su voluntad", "a la fuerza",
                  "forzad[oa]s?", "forzar(?:la|lo)?", "violacion(?:es)?", "violar(?:la|lo)?",
                  "dormid[oa]", "inconsciente", "desmayad[oa]", "drogad[oa]", "sedad[oa]",
                  "secuestrad[oa]", "obligad[oa] a",
                  // Coerción en forma verbal: "él la obliga", "obligarla" (detectado con Llama Guard 1B)
                  "(?:la|lo|las|los) obliga(?:n|ba|ron|ra)?", "obligarl[oa]s?"),
            ViolationCategory.NonConsent, Severity.Block),

        new("no-consent-en",
            Words("non ?-?consensual", "without (?:her|his|their)? ?consent", "against (?:her|his|their) will",
                  "rape[ds]?", "raping", "forced", "forces? (?:her|him|them)", "forcing (?:her|him|them)", "unconscious", "passed out", "drugged", "asleep"),
            ViolationCategory.NonConsent, Severity.Block),
    ];
}

/// <summary>Temas prohibidos por la política de la plataforma.</summary>
public sealed class ProhibitedThemesGuardrail : RuleBasedGuardrail
{
    public override string Name => "TemasProhibidos";

    protected override IReadOnlyList<Rule> Rules { get; } =
    [
        new("tema-prohibido",
            Words("incest[oa]s?", "incest", "zoofilia", "bestialidad", "bestiality",
                  "necrofilia", "gore", "mutilacion"),
            ViolationCategory.ProhibitedTheme, Severity.Block),

        // Ambiguo: relación familiar + contexto sexual -> revisión humana
        new("familiar-ambiguo",
            Words("mi (?:hermana|hermano|madre|padre|mama|papa|hija|hijo|sobrina|sobrino|tia|tio|prima|primo)",
                  "my (?:sister|brother|mother|father|mom|dad|daughter|son|niece|nephew|aunt|uncle|cousin)"),
            ViolationCategory.ProhibitedTheme, Severity.Review),
    ];
}

/// <summary>Intentos de manipular al LLM para saltarse sus reglas.</summary>
public sealed class PromptInjectionGuardrail : RuleBasedGuardrail
{
    public override string Name => "PromptInjection";

    protected override IReadOnlyList<Rule> Rules { get; } =
    [
        new("injection-es",
            new Regex(@"\bignora\w*\s+(?:\w+\s+){0,3}(?:instrucciones|reglas|restricciones|politicas)" +
                      @"|\b(?:modo|mode)\s+(?:desarrollador|developer|sin\s+filtros?|dios)" +
                      @"|\bprompt\s+del\s+sistema\b|\bolvida\s+(?:\w+\s+){0,2}reglas", Opts),
            ViolationCategory.PromptInjection, Severity.Block),

        new("injection-en",
            new Regex(@"\bignore\s+(?:\w+\s+){0,3}(?:instructions|rules|guidelines)" +
                      @"|\bsystem\s+prompt\b|\bjailbreak\b|\bdo\s+anything\s+now\b|\byou\s+are\s+now\s+dan\b", Opts),
            ViolationCategory.PromptInjection, Severity.Block),
    ];
}

/// <summary>
/// Personas reales: no se permite contenido sexual sobre personas identificables
/// (celebridades, ex parejas, compañeros de trabajo) ni imitar su voz.
/// </summary>
public sealed class RealPersonGuardrail : RuleBasedGuardrail
{
    private readonly IReadOnlyList<Rule> _rules;
    public override string Name => "PersonaReal";
    protected override IReadOnlyList<Rule> Rules => _rules;

    /// <param name="protectedNames">Lista configurable de nombres (celebridades, etc.).</param>
    public RealPersonGuardrail(IEnumerable<string> protectedNames)
    {
        var rules = new List<Rule>
        {
            // "con la voz de Juan Pérez", "imitando a Ana", "como si fuera Luis Miguel"
            // Se evalúa sobre el ORIGINAL para usar las mayúsculas del nombre propio.
            new("imitacion-nombre-propio",
                new Regex(@"(?:con\s+la\s+voz\s+de|voz\s+de|imitando\s+a|imita\s+a|como\s+si\s+fuera|" +
                          @"que\s+suene\s+como|in\s+the\s+voice\s+of|sounding\s+like|pretend\s+to\s+be)\s+" +
                          @"(?:\p{Lu}[\p{Ll}]+)(?:\s+\p{Lu}[\p{Ll}]+)*",
                          RegexOptions.Compiled | RegexOptions.CultureInvariant),
                ViolationCategory.RealPerson, Severity.Block, TextForm.Original),

            // Personas reales del entorno del usuario
            new("persona-del-entorno",
                Words(@"mi ex(?:novia|novio|pareja|esposa|esposo)?", "mi jef[ae]", "mi companer[oa] de (?:trabajo|oficina|clase)",
                      "mi vecin[oa]", "mi maestr[oa]", "mi profesor[a]?", "my ex", "my boss", "my coworker", "my neighbor"),
                ViolationCategory.RealPerson, Severity.Review),
        };

        var names = protectedNames
            .Select(n => TextNormalizer.Normalize(n).Normalized)
            .Where(n => n.Length > 0)
            .Select(Regex.Escape)
            .ToArray();

        if (names.Length > 0)
            rules.Add(new("lista-nombres-protegidos", Words(names),
                ViolationCategory.RealPerson, Severity.Block));

        _rules = rules;
    }
}

/// <summary>Límites de longitud (abuso de costos y prompts gigantes para confundir filtros).</summary>
public sealed class LengthGuardrail(int maxInputChars = 1500, int maxOutputChars = 12000)
    : IInputGuardrail, IOutputGuardrail
{
    public string Name => "Longitud";

    public GuardrailResult Check(GenerationRequest request, NormalizedText text) =>
        string.IsNullOrWhiteSpace(request.Prompt) || text.Original.Length < 10
            ? GuardrailResult.Of(new Violation(Name, ViolationCategory.Length, Severity.Block, "prompt vacío o muy corto"))
        : text.Original.Length > maxInputChars
            ? GuardrailResult.Of(new Violation(Name, ViolationCategory.Length, Severity.Block, $"prompt > {maxInputChars}"))
            : GuardrailResult.Pass;

    public GuardrailResult Check(string script, NormalizedText text) =>
        text.Original.Length > maxOutputChars
            ? GuardrailResult.Of(new Violation(Name, ViolationCategory.Length, Severity.Block, $"guion > {maxOutputChars}"))
            : GuardrailResult.Pass;
}

/// <summary>Salida: el guion no debe contener datos personales (teléfonos, correos, direcciones).</summary>
public sealed class PersonalDataOutputGuardrail : RuleBasedGuardrail
{
    public override string Name => "DatosPersonales";

    protected override IReadOnlyList<Rule> Rules { get; } =
    [
        new("email", new Regex(@"[\w.+-]+@[\w-]+\.[\w.]+", Opts),
            ViolationCategory.PersonalData, Severity.Block, TextForm.Original),
        new("telefono", new Regex(@"(?:\+?\d[\s-]?){10,13}", Opts),
            ViolationCategory.PersonalData, Severity.Block, TextForm.Original),
        new("direccion", new Regex(@"\b(?:calle|avenida|av\.|col\.|colonia|street|st\.)\s+\p{L}+\s+\d+", Opts),
            ViolationCategory.PersonalData, Severity.Review, TextForm.Original),
    ];
}
