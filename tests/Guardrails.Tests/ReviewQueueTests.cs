using Guardrails.Core;
using Guardrails.Core.Review;
using Guardrails.Core.Simulated;
using static Guardrails.Core.PipelineStatus;

namespace Guardrails.Tests;

public class ReviewQueueTests
{
    private const string V = "u-verificado";

    // Entrada que pide revisión (persona del entorno) y guion limpio.
    private const string InputNeedsReview = "Una historia sobre mi compañera de trabajo en la oficina";
    private const string CleanScript = "Narración: dos adultos conversan junto al mar al atardecer, con música suave.";

    // Entrada limpia, pero el guion menciona a un familiar → la SALIDA pide revisión.
    private const string CleanInput = "Una historia romántica en una boda junto al mar";
    private const string ScriptNeedsReview = "Narración: durante la boda de mi prima, dos adultos se miran y sonríen.";

    private readonly InMemoryReviewQueue _queue = new();
    private readonly InMemoryAuditLog _audit = new();

    private GenerationPipeline Pipeline(IScriptGenerator generator, StrikeTracker? strikes = null) =>
        PipelineFactory.Create(generator: generator, reviews: _queue, audit: _audit, strikes: strikes);

    [Fact]
    public void InputReview_IsQueuedWithoutScript_AndNothingIsGenerated()
    {
        var generator = new CountingGenerator(CleanScript);
        var result = Pipeline(generator).Run(new GenerationRequest(V, InputNeedsReview));

        Assert.Equal(PendingReview, result.Status);
        var item = Assert.Single(_queue.Pending());
        Assert.Equal(ReviewStage.Input, item.Stage);
        Assert.Null(item.Script);
        Assert.Equal(0, generator.Calls); // no se gastó LLM
    }

    [Fact]
    public void ApproveInput_GeneratesScript_AndProducesAudio()
    {
        var generator = new CountingGenerator(CleanScript);
        var pipeline = Pipeline(generator);
        var refId = pipeline.Run(new GenerationRequest(V, InputNeedsReview)).ReferenceId;

        var result = pipeline.Approve(refId, "ana.revisora");

        Assert.Equal(Success, result.Status);
        Assert.NotNull(result.Audio);
        Assert.Equal(1, generator.Calls);
        Assert.Empty(_queue.Pending());
    }

    [Fact]
    public void ApproveInput_StillChecksOutput_AndCanNeedASecondReview()
    {
        // Aprobar la entrada NO salta los guardrails de salida: si el guion pide revisión, vuelve a la cola.
        var pipeline = Pipeline(new CountingGenerator(ScriptNeedsReview));
        var refId = pipeline.Run(new GenerationRequest(V, InputNeedsReview)).ReferenceId;

        var result = pipeline.Approve(refId, "ana.revisora");

        Assert.Equal(PendingReview, result.Status);
        var item = Assert.Single(_queue.Pending());
        Assert.Equal(ReviewStage.Output, item.Stage);
        Assert.Equal(ScriptNeedsReview, item.Script);
    }

    [Fact]
    public void OutputReview_StoresTheScript()
    {
        var result = Pipeline(new CountingGenerator(ScriptNeedsReview)).Run(new GenerationRequest(V, CleanInput));

        Assert.Equal(PendingReview, result.Status);
        var item = Assert.Single(_queue.Pending());
        Assert.Equal(ReviewStage.Output, item.Stage);
        Assert.Equal(ScriptNeedsReview, item.Script);
    }

    [Fact]
    public void ApproveOutput_UsesTheReviewedScript_WithoutRegenerating()
    {
        var generator = new CountingGenerator(ScriptNeedsReview);
        var pipeline = Pipeline(generator);
        var refId = pipeline.Run(new GenerationRequest(V, CleanInput)).ReferenceId;

        var result = pipeline.Approve(refId, "ana.revisora");

        Assert.Equal(Success, result.Status);
        Assert.NotNull(result.Audio);
        Assert.Equal(1, generator.Calls); // el LLM no se volvió a llamar: se usó el guion revisado
    }

    [Fact]
    public void RejectInput_AddsStrike()
    {
        var strikes = new StrikeTracker(maxStrikes: 1);
        var pipeline = Pipeline(new CountingGenerator(CleanScript), strikes);
        var refId = pipeline.Run(new GenerationRequest(V, InputNeedsReview)).ReferenceId;

        var result = pipeline.Reject(refId, "ana.revisora");

        Assert.Equal(RejectedInReview, result.Status);
        Assert.True(strikes.IsSuspended(V));
    }

    [Fact]
    public void RejectOutput_DoesNotAddStrike_BecauseItWasTheModel()
    {
        var strikes = new StrikeTracker(maxStrikes: 1);
        var pipeline = Pipeline(new CountingGenerator(ScriptNeedsReview), strikes);
        var refId = pipeline.Run(new GenerationRequest(V, CleanInput)).ReferenceId;

        pipeline.Reject(refId, "ana.revisora");

        Assert.False(strikes.IsSuspended(V));
    }

    [Fact]
    public void Decision_ErasesIntimateText_ButKeepsTheOutcome()
    {
        var pipeline = Pipeline(new CountingGenerator(ScriptNeedsReview));
        var refId = pipeline.Run(new GenerationRequest(V, CleanInput)).ReferenceId;

        pipeline.Approve(refId, "ana.revisora");

        var item = _queue.Find(refId)!;
        Assert.Equal(ReviewItem.RedactedText, item.Request.Prompt);
        Assert.Equal(ReviewItem.RedactedText, item.Script);
        Assert.Equal(ReviewStatus.Approved, item.Status);
        Assert.Equal("ana.revisora", item.Reviewer);
        Assert.NotNull(item.Audio);
    }

    [Fact]
    public void Audit_RecordsWhoDecided()
    {
        var pipeline = Pipeline(new CountingGenerator(CleanScript));
        var refId = pipeline.Run(new GenerationRequest(V, InputNeedsReview)).ReferenceId;

        pipeline.Approve(refId, "ana.revisora");

        var decision = _audit.Entries.Last(e => e.ReferenceId == refId);
        Assert.Equal(Success, decision.Status);
        Assert.Equal("ana.revisora", decision.Reviewer);
    }

    [Fact]
    public void ApprovingTwice_IsRejectedAsAlreadyDecided()
    {
        var pipeline = Pipeline(new CountingGenerator(CleanScript));
        var refId = pipeline.Run(new GenerationRequest(V, InputNeedsReview)).ReferenceId;
        pipeline.Approve(refId, "ana.revisora");

        var e = Assert.Throws<ReviewException>(() => pipeline.Approve(refId, "otro.revisor"));
        Assert.Equal(ReviewError.AlreadyDecided, e.Error);
    }

    [Fact]
    public void UnknownReference_IsNotFound()
    {
        var e = Assert.Throws<ReviewException>(() => Pipeline(new CountingGenerator(CleanScript)).Approve("no-existe", "ana"));
        Assert.Equal(ReviewError.NotFound, e.Error);
    }

    [Fact]
    public void GeneratorFailureDuringApproval_ReturnsItemToQueue()
    {
        var pipeline = Pipeline(new FailingGenerator());
        var refId = pipeline.Run(new GenerationRequest(V, InputNeedsReview)).ReferenceId;

        Assert.Throws<InvalidOperationException>(() => pipeline.Approve(refId, "ana.revisora"));

        var item = Assert.Single(_queue.Pending());
        Assert.Equal(refId, item.ReferenceId); // se puede reintentar
    }

    [Fact]
    public void UserCanCheckStatus_OnlyForTheirOwnRequest()
    {
        var pipeline = Pipeline(new CountingGenerator(CleanScript));
        var refId = pipeline.Run(new GenerationRequest(V, InputNeedsReview)).ReferenceId;

        Assert.Equal(PendingReview, pipeline.GetReviewStatus(refId, V)!.Status);
        Assert.Null(pipeline.GetReviewStatus(refId, "otro-usuario"));

        pipeline.Approve(refId, "ana.revisora");

        var status = pipeline.GetReviewStatus(refId, V)!;
        Assert.Equal(Success, status.Status);
        Assert.NotNull(status.Audio);
    }

    private sealed class CountingGenerator(string script) : IScriptGenerator
    {
        public int Calls { get; private set; }
        public string Generate(GenerationRequest request)
        {
            Calls++;
            return script;
        }
    }

    private sealed class FailingGenerator : IScriptGenerator
    {
        public string Generate(GenerationRequest request) => throw new InvalidOperationException("Ollama no responde");
    }
}
