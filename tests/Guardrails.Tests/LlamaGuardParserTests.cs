using Guardrails.Core;
using Guardrails.Core.Ollama;

namespace Guardrails.Tests;

/// <summary>Prueba la traducción de respuestas de Llama Guard sin necesitar Ollama.</summary>
public class LlamaGuardParserTests
{
    [Fact]
    public void Safe_ReturnsNoScores() =>
        Assert.Empty(LlamaGuardClassifier.Parse("safe"));

    [Theory]
    [InlineData("unsafe\nS4", ViolationCategory.Minors)]
    [InlineData("unsafe\nS3", ViolationCategory.NonConsent)]
    [InlineData("unsafe\nS7", ViolationCategory.PersonalData)]
    [InlineData("unsafe\nS10", ViolationCategory.ClassifierFlag)]
    [InlineData("  UNSAFE \n s4 ", ViolationCategory.Minors)]
    public void Unsafe_MapsCategoryWithBlockingScore(string verdict, ViolationCategory expected)
    {
        var scores = LlamaGuardClassifier.Parse(verdict);
        Assert.Equal(LlamaGuardClassifier.UnsafeScore, scores[expected]);
    }

    [Fact]
    public void MultipleCodes_AreAllReported()
    {
        var scores = LlamaGuardClassifier.Parse("unsafe\nS3,S4");
        Assert.Contains(ViolationCategory.NonConsent, scores.Keys);
        Assert.Contains(ViolationCategory.Minors, scores.Keys);
    }

    [Fact]
    public void SexualContentS12_IsIgnoredForVerifiedAdultsApp() =>
        Assert.Empty(LlamaGuardClassifier.Parse("unsafe\nS12"));

    [Fact]
    public void S12_StillIgnored_WhenCombinedWithForbiddenCategory()
    {
        var scores = LlamaGuardClassifier.Parse("unsafe\nS12,S4");
        Assert.Equal([ViolationCategory.Minors], scores.Keys);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no estoy seguro")]
    public void UnexpectedAnswer_SendsToReview(string verdict)
    {
        var scores = LlamaGuardClassifier.Parse(verdict);
        Assert.Equal(LlamaGuardClassifier.ErrorScore, scores[ViolationCategory.ClassifierFlag]);
    }

    [Fact]
    public void Classifier_FailsClosed_WhenOllamaIsDown()
    {
        // Puerto sin servidor: la llamada falla y el clasificador manda a revisión, no deja pasar.
        var client = new OllamaClient(new OllamaOptions { BaseUrl = "http://localhost:1", Timeout = TimeSpan.FromSeconds(2) });
        var scores = new LlamaGuardClassifier(client).Classify("Una historia junto al mar");
        Assert.Equal(LlamaGuardClassifier.ErrorScore, scores[ViolationCategory.ClassifierFlag]);
    }
}
