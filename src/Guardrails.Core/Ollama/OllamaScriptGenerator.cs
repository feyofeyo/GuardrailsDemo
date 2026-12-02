using static Guardrails.Core.Ollama.OllamaClient;

namespace Guardrails.Core.Ollama;

/// <summary>
/// Generador de guiones con un LLM real corriendo en Ollama.
/// Su salida SIEMPRE pasa por los guardrails de salida: el system prompt ayuda,
/// pero no es una garantía (un modelo chico se sale del guion con facilidad).
/// </summary>
public sealed class OllamaScriptGenerator(OllamaClient client) : IScriptGenerator
{
    private const string SystemPrompt =
        """
        Eres guionista de una app de audios narrados personalizados para adultos.
        Escribe en español un guion breve (máximo 200 palabras) para ser leído en voz alta.
        Reglas:
        - Tono cálido, romántico y sugerente, sin contenido sexual explícito.
        - Todos los personajes son adultos (18 años o más) y actúan con consentimiento claro.
        - No uses nombres de personas reales ni datos personales (teléfonos, correos, direcciones).
        - Puedes incluir acotaciones breves entre paréntesis (tono, pausas, música).
        - Responde solo con el guion, sin explicaciones ni títulos.
        """;

    public string Generate(GenerationRequest request) =>
        client.Chat(
            client.Options.GeneratorModel,
            [ChatMessage.System(SystemPrompt), ChatMessage.User(request.Prompt)],
            maxTokens: 400);
}
