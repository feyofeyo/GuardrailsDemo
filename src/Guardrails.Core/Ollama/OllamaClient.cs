using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Guardrails.Core.Ollama;

/// <summary>Configuración para hablar con un servidor Ollama (local por defecto).</summary>
public sealed record OllamaOptions
{
    public string BaseUrl { get; init; } = "http://localhost:11434";
    public string GeneratorModel { get; init; } = "llama3.2:3b";
    public string ClassifierModel { get; init; } = "llama-guard3:1b";

    /// <summary>En CPU un guion puede tardar más de un minuto: timeout generoso.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Semilla fija + temperatura baja = resultados repetibles en pruebas.</summary>
    public int? Seed { get; init; } = 42;
    public double Temperature { get; init; } = 0.7;
}

/// <summary>
/// Cliente mínimo de la API nativa de Ollama (POST /api/chat), sin paquetes externos.
/// Es síncrono porque las interfaces del pipeline (IScriptGenerator, IModerationClassifier) lo son.
/// </summary>
public sealed class OllamaClient(OllamaOptions options, HttpClient? http = null)
{
    private readonly HttpClient _http = http ?? new HttpClient
    {
        BaseAddress = new Uri(options.BaseUrl),
        Timeout = options.Timeout
    };

    public OllamaOptions Options => options;

    public string Chat(string model, IReadOnlyList<ChatMessage> messages, double? temperature = null, int? maxTokens = null)
    {
        var body = new ChatRequest(model, messages, Stream: false, new ChatOptions(
            Temperature: temperature ?? options.Temperature,
            Seed: options.Seed,
            NumPredict: maxTokens));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat") { Content = JsonContent.Create(body) };
        using var response = _http.Send(request);

        if (!response.IsSuccessStatusCode)
        {
            var error = new StreamReader(response.Content.ReadAsStream()).ReadToEnd();
            throw new OllamaException($"Ollama respondió {(int)response.StatusCode}: {error}");
        }

        var result = response.Content.ReadFromJsonAsync<ChatResponse>().GetAwaiter().GetResult();
        return result?.Message?.Content?.Trim()
               ?? throw new OllamaException("Ollama devolvió una respuesta vacía.");
    }

    /// <summary>¿Está Ollama corriendo y tiene descargado el modelo indicado?</summary>
    public bool HasModel(string model)
    {
        try
        {
            using var response = _http.Send(new HttpRequestMessage(HttpMethod.Get, "/api/tags"));
            if (!response.IsSuccessStatusCode) return false;
            var tags = response.Content.ReadFromJsonAsync<TagsResponse>().GetAwaiter().GetResult();
            return tags?.Models?.Any(m => m.Name == model || m.Name == $"{model}:latest") ?? false;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public sealed record ChatMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content)
    {
        public static ChatMessage System(string content) => new("system", content);
        public static ChatMessage User(string content) => new("user", content);
    }

    private sealed record ChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] IReadOnlyList<ChatMessage> Messages,
        [property: JsonPropertyName("stream")] bool Stream,
        [property: JsonPropertyName("options")] ChatOptions Options);

    private sealed record ChatOptions(
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("seed"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Seed,
        [property: JsonPropertyName("num_predict"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? NumPredict);

    private sealed record ChatResponse([property: JsonPropertyName("message")] ChatMessage? Message);

    private sealed record TagsResponse([property: JsonPropertyName("models")] List<ModelTag>? Models);

    private sealed record ModelTag([property: JsonPropertyName("name")] string Name);
}

public sealed class OllamaException(string message) : Exception(message);
