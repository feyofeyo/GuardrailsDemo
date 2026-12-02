using Guardrails.Core;

namespace Guardrails.Tests;

public class TextNormalizerTests
{
    [Theory]
    [InlineData("M-E-N-O-R", "menor")]
    [InlineData("Niñaaaa", "ninaa")]
    public void Normalize_ProducesExpectedNormalizedText(string input, string expected) =>
        Assert.Equal(expected, TextNormalizer.Normalize(input).Normalized);

    [Fact]
    public void Normalize_KeepsAges_InPlainText() =>
        Assert.Equal("15 anos", TextNormalizer.Normalize("15 años").Plain);
}
