using Guardrails.Core;
using Guardrails.Core.Simulated;

namespace Guardrails.Tests;

public class AuditTests
{
    [Fact]
    public void Run_StoresSha256_NeverThePromptText()
    {
        var audit = new InMemoryAuditLog();
        var prompt = "Texto íntimo del usuario que no debe quedar en logs";

        PipelineFactory.Create(audit: audit).Run(new GenerationRequest("u-verificado", prompt));

        var entry = Assert.Single(audit.Entries);
        Assert.Equal(64, entry.PromptSha256.Length);
        Assert.DoesNotContain("intimo", entry.PromptSha256);
    }
}
