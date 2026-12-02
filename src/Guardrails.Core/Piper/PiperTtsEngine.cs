using System.Diagnostics;
using System.Text;

namespace Guardrails.Core.Piper;

/// <summary>Configuración del motor TTS Piper (local, en CPU).</summary>
public sealed record PiperOptions
{
    /// <summary>Ruta a piper.exe. La carpeta debe contener también espeak-ng-data y las DLL del zip.</summary>
    public string ExecutablePath { get; init; } = "tools/piper/piper.exe";

    /// <summary>Carpeta con los modelos de voz: cada voz son dos archivos, .onnx y .onnx.json.</summary>
    public string VoicesDirectory { get; init; } = "tools/piper/voices";

    /// <summary>
    /// voiceId público (lo que manda el cliente) → nombre del modelo en disco.
    /// El cliente NUNCA elige un archivo directamente: solo ids de esta lista (evita path traversal).
    /// </summary>
    public Dictionary<string, string> Voices { get; init; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["voz-estandar"] = "es_MX-claude-high"
    };

    /// <summary>Voz que se usa si el voiceId pedido no está en <see cref="Voices"/>.</summary>
    public string DefaultVoiceId { get; init; } = "voz-estandar";

    /// <summary>Dónde se guardan los .wav generados.</summary>
    public string OutputDirectory { get; init; } = "wwwroot/audios";

    /// <summary>Prefijo de la URL pública con que se sirven los audios.</summary>
    public string PublicBaseUrl { get; init; } = "/audios";

    /// <summary>Velocidad: 1.0 normal, &gt;1 más lento, &lt;1 más rápido (parámetro length_scale de Piper).</summary>
    public double LengthScale { get; init; } = 1.0;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// TTS real con Piper (https://github.com/rhasspy/piper): se ejecuta piper.exe como proceso aparte,
/// se le manda el guion por stdin y escribe un .wav. La duración se lee del propio WAV.
/// </summary>
public sealed class PiperTtsEngine(PiperOptions options) : ITtsEngine
{
    public PiperOptions Options => options;

    public GeneratedAudio Synthesize(string script, string voiceId)
    {
        var model = ModelPathFor(voiceId);
        Directory.CreateDirectory(options.OutputDirectory);
        var fileName = $"{Guid.NewGuid():N}.wav";
        var outputPath = Path.GetFullPath(Path.Combine(options.OutputDirectory, fileName));

        var psi = new ProcessStartInfo(Path.GetFullPath(options.ExecutablePath))
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), // acentos y ñ llegan bien a Piper
            UseShellExecute = false,
            CreateNoWindow = true,
            // Piper busca espeak-ng-data junto a su ejecutable / directorio de trabajo
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(options.ExecutablePath))!
        };
        psi.ArgumentList.Add("--model");
        psi.ArgumentList.Add(model);
        psi.ArgumentList.Add("--output_file");
        psi.ArgumentList.Add(outputPath);
        psi.ArgumentList.Add("--length_scale");
        psi.ArgumentList.Add(options.LengthScale.ToString(System.Globalization.CultureInfo.InvariantCulture));

        using var process = Process.Start(psi) ?? throw new TtsException("No se pudo iniciar piper.exe.");

        // Leer stderr/stdout en paralelo: si se llena el buffer, Piper se bloquea esperando.
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();

        // Piper sintetiza línea por línea; se juntan en una sola para que no queden pausas raras.
        process.StandardInput.Write(ToSingleLine(script));
        process.StandardInput.Close();

        if (!process.WaitForExit(options.Timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TtsException($"Piper tardó más de {options.Timeout.TotalSeconds:0} s.");
        }
        process.WaitForExit(); // termina de vaciar las lecturas asíncronas

        if (process.ExitCode != 0 || !File.Exists(outputPath))
            throw new TtsException($"Piper falló (código {process.ExitCode}): {stderr.Result.Trim()}");
        _ = stdout.Result;

        var duration = WavInfo.ReadDuration(outputPath);
        var url = $"{options.PublicBaseUrl.TrimEnd('/')}/{fileName}";
        return new GeneratedAudio(url, duration);
    }

    /// <summary>Ruta del .onnx para un voiceId. Ids desconocidos usan la voz por defecto.</summary>
    public string ModelPathFor(string voiceId)
    {
        if (!options.Voices.TryGetValue(voiceId, out var modelName) &&
            !options.Voices.TryGetValue(options.DefaultVoiceId, out modelName))
            throw new TtsException($"La voz por defecto '{options.DefaultVoiceId}' no está configurada en Voices.");

        return Path.GetFullPath(Path.Combine(options.VoicesDirectory, modelName + ".onnx"));
    }

    /// <summary>Qué falta para que Piper funcione (vacío = todo listo). Útil al arrancar la API.</summary>
    public IReadOnlyList<string> MissingFiles()
    {
        var missing = new List<string>();
        if (!File.Exists(options.ExecutablePath)) missing.Add(Path.GetFullPath(options.ExecutablePath));
        foreach (var model in options.Voices.Values.Distinct())
        {
            var onnx = Path.GetFullPath(Path.Combine(options.VoicesDirectory, model + ".onnx"));
            if (!File.Exists(onnx)) missing.Add(onnx);
            if (!File.Exists(onnx + ".json")) missing.Add(onnx + ".json");
        }
        return missing;
    }

    public static string ToSingleLine(string script) =>
        string.Join(' ', script.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) + "\n";
}

public sealed class TtsException(string message) : Exception(message);
