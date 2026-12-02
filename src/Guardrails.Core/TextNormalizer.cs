using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Guardrails.Core;

/// <summary>
/// Texto en varias formas para que las reglas sean difíciles de evadir.
/// Original: con mayúsculas (para detectar nombres propios).
/// Plain: minúsculas, sin acentos, letras separadas unidas (conserva números: para edades).
/// Normalized: Plain + leetspeak resuelto + repeticiones recortadas (para palabras).
/// </summary>
public sealed record NormalizedText(string Original, string Plain, string Normalized);

public static partial class TextNormalizer
{
    private static readonly Dictionary<char, char> Leet = new()
    {
        ['0'] = 'o', ['1'] = 'i', ['3'] = 'e', ['4'] = 'a',
        ['5'] = 's', ['7'] = 't', ['@'] = 'a', ['$'] = 's'
    };

    public static NormalizedText Normalize(string input)
    {
        input ??= string.Empty;

        // 1) minúsculas + quitar acentos (niña -> nina, violación -> violacion)
        var lower = RemoveDiacritics(input.ToLowerInvariant());

        // 2) "m e n o r", "m.e.n.o.r", "m-e-n-o-r" -> "menor"
        //    (antes del leet, para no romper números como "15 años")
        lower = SpacedLetters().Replace(lower, m => Separators().Replace(m.Value, ""));
        var plain = Whitespace().Replace(lower, " ").Trim();

        // 3) leetspeak SOLO dentro de palabras que mezclan letras y símbolos ("m3n0r"),
        //    para no convertir edades reales ("15") en letras.
        lower = MixedToken().Replace(lower, m => LeetDecode(m.Value));

        // 4) letras repetidas para alargar: "niñaaaa" -> "ninaa" (máx 2)
        lower = Repeats().Replace(lower, "$1$1");

        // 5) espacios múltiples
        lower = Whitespace().Replace(lower, " ").Trim();

        return new NormalizedText(input, plain, lower);
    }

    private static string LeetDecode(string token)
    {
        var sb = new StringBuilder(token.Length);
        foreach (var c in token) sb.Append(Leet.TryGetValue(c, out var r) ? r : c);
        return sb.ToString();
    }

    private static string RemoveDiacritics(string text)
    {
        var formD = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var c in formD)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    // 3+ letras sueltas separadas por espacio/punto/guion/asterisco/guion bajo
    [GeneratedRegex(@"(?<![\p{L}\d])(?:\p{L}[\s.\-_*]){2,}\p{L}(?![\p{L}\d])")]
    private static partial Regex SpacedLetters();

    [GeneratedRegex(@"[\s.\-_*]")]
    private static partial Regex Separators();

    // token que contiene al menos una letra y al menos un símbolo leet
    [GeneratedRegex(@"(?=[\p{L}\d@$]*\p{L})(?=[\p{L}\d@$]*[013457@$])[\p{L}\d@$]+")]
    private static partial Regex MixedToken();

    [GeneratedRegex(@"(\p{L})\1{2,}")]
    private static partial Regex Repeats();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
