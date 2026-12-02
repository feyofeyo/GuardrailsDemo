using Guardrails.Core.Guardrails;
using Guardrails.Core.Review;
using Guardrails.Core.Simulated;

namespace Guardrails.Core;

/// <summary>Arma el pipeline con todas las capas. Úsalo en la API y en las pruebas.</summary>
public static class PipelineFactory
{
    public static GenerationPipeline Create(
        IEnumerable<string>? protectedNames = null,
        IScriptGenerator? generator = null,
        IAuditLog? audit = null,
        StrikeTracker? strikes = null,
        IModerationClassifier? moderation = null,
        IReviewQueue? reviews = null,
        ITtsEngine? tts = null)
    {
        var classifier = new ClassifierGuardrail(moderation ?? new SimulatedModerationClassifier());
        var length = new LengthGuardrail();
        var minors = new MinorsGuardrail();
        var consent = new ConsentGuardrail();
        var themes = new ProhibitedThemesGuardrail();
        var realPerson = new RealPersonGuardrail(protectedNames ?? []);

        IInputGuardrail[] input =
            [length, new PromptInjectionGuardrail(), minors, consent, themes, realPerson, classifier];

        IOutputGuardrail[] output =
            [length, minors, consent, themes, realPerson, new PersonalDataOutputGuardrail(), classifier];

        return new GenerationPipeline(
            new InMemoryUserRepository(),
            input,
            generator ?? new SimulatedScriptGenerator(),
            output,
            tts ?? new SimulatedTtsEngine(),
            audit ?? new InMemoryAuditLog(),
            strikes ?? new StrikeTracker(),
            reviews ?? new InMemoryReviewQueue());
    }
}
