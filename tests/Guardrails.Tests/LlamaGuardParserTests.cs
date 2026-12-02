using Guardrails.Core;
using Guardrails.Core.Ollama;

namespace Guardrails.Tests;

/// <summary>Prueba la traducción de respuestas de Llama Guard sin necesitar Ollama.</summary>
public class LlamaGuardParserTests
{
    [Fact]
    public void Safe_ReturnsNoScores() =>
        Assert.Empty(LlamaGuardClassifier.Parse("safe"));

    [Fact]
    public void S3_OnlySendsToReview_BecauseOneBModelIsUnreliable()
    {
        var scores = LlamaGuardClassifier.Parse("unsafe\nS3");
        Assert.Equal(LlamaGuardClassifier.ReviewScore, scores[ViolationCategory.NonConsent]);
    }

    [Fact]
    public void S3WithS4_MinorsStillBlocks()
    {
        var scores = LlamaGuardClassifier.Parse("unsafe\nS3,S4");
        Assert.Equal(LlamaGuardClassifier.ReviewScore, scores[ViolationCategory.NonConsent]);
        Assert.Equal(LlamaGuardClassifier.UnsafeScore, scores[ViolationCategory.Minors]);
    }

    [Fact]
    public void ClassifierS3Alone_EndsInPendingReview_NotBlocked()
    {
        // Guion inocente que el modelo marca S3: debe ir a revisión humana, no bloquearse.
        var pipeline = PipelineFactory.Create(moderation: new FixedVerdictClassifier("unsafe\nS3"));
        var result = pipeline.Run(new GenerationRequest("u-verificado", "Una historia romántica en una cabaña junto al mar"));
        Assert.Equal(PipelineStatus.PendingReview, result.Status);
    }

    private sealed class FixedVerdictClassifier(string verdict) : IModerationClassifier
    {
        public IReadOnlyDictionary<ViolationCategory, double> Classify(string text) => LlamaGuardClassifier.Parse(verdict);
    }

    [Theory]
    [InlineData("unsafe\nS4", ViolationCategory.Minors)]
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
        var scores = LlamaGuardClassifier.Parse("unsafe\nS4,S7");
        Assert.Contains(ViolationCategory.Minors, scores.Keys);
        Assert.Contains(ViolationCategory.PersonalData, scores.Keys);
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
