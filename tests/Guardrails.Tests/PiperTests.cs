using System.Text;
using Guardrails.Core;
using Guardrails.Core.Piper;
using static Guardrails.Core.PipelineStatus;

namespace Guardrails.Tests;

public class WavInfoTests
{
    /// <summary>Arma un WAV PCM en memoria: 22050 Hz, mono, 16 bits (como las voces "medium" de Piper).</summary>
    private static MemoryStream Wav(double seconds, bool extraChunk = false)
    {
        const int rate = 22050, channels = 1, bits = 16;
        var byteRate = rate * channels * bits / 8;
        var dataSize = (int)(seconds * byteRate);
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8); w.Write(0); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels);
            w.Write(rate); w.Write(byteRate); w.Write((short)(channels * bits / 8)); w.Write((short)bits);
            if (extraChunk) { w.Write("LIST"u8); w.Write(3); w.Write(new byte[4]); } // tamaño impar + relleno
            w.Write("data"u8); w.Write(dataSize); w.Write(new byte[dataSize]);
        }
        ms.Position = 0;
        return ms;
    }

    [Theory]
    [InlineData(2.5, false)]
    [InlineData(10, true)]
    public void ReadDuration_UsesDataSizeAndByteRate(double seconds, bool extraChunk)
    {
        var duration = WavInfo.ReadDuration(Wav(seconds, extraChunk));
        Assert.Equal(seconds, duration.TotalSeconds, precision: 3);
    }

    [Fact]
    public void ReadDuration_RejectsNonWav()
    {
        Assert.Throws<InvalidDataException>(() => WavInfo.ReadDuration(new MemoryStream("ID3 no es wav"u8.ToArray())));
    }
}

public class PiperVoiceTests
{
    private static readonly PiperTtsEngine Engine = new(new PiperOptions
    {
        VoicesDirectory = "voces",
        Voices = new(StringComparer.OrdinalIgnoreCase) { ["voz-estandar"] = "es_MX-claude-high", ["voz-argentina"] = "es_AR-daniela-high" }
    });

    [Fact]
    public void KnownVoice_MapsToItsModel()
    {
        Assert.EndsWith(Path.Combine("voces", "es_AR-daniela-high.onnx"), Engine.ModelPathFor("VOZ-ARGENTINA"));
    }

    [Theory]
    [InlineData("no-existe")]
    [InlineData("../../windows/system32/algo")] // el cliente no puede elegir archivos
    public void UnknownVoice_FallsBackToDefault(string voiceId)
    {
        Assert.EndsWith(Path.Combine("voces", "es_MX-claude-high.onnx"), Engine.ModelPathFor(voiceId));
    }

    [Fact]
    public void Script_IsJoinedIntoOneLine()
    {
        Assert.Equal("Hola. Segunda línea.\n", PiperTtsEngine.ToSingleLine("  Hola.\r\n\r\nSegunda línea.  \n"));
    }
}

/// <summary>
/// Pruebas con Piper real. Solo corren con GUARDRAILS_PIPER=1 y los archivos en tools/piper (ver README).
/// </summary>
[Trait("Category", "Integration")]
public class PiperIntegrationTests
{
    private static readonly string Root = FindRepoRoot();

    private static PiperTtsEngine Engine(string outputDir) => new(new PiperOptions
    {
        ExecutablePath = Path.Combine(Root, "tools", "piper", "piper.exe"),
        VoicesDirectory = Path.Combine(Root, "tools", "piper", "voices"),
        OutputDirectory = outputDir
    });

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GuardrailsDemo.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? AppContext.BaseDirectory;
    }

    [Fact]
    public void Synthesize_WritesPlayableWavWithRealDuration()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GUARDRAILS_PIPER") == "1",
            "Define GUARDRAILS_PIPER=1 para correr pruebas con Piper.");
        var outDir = Path.Combine(Path.GetTempPath(), "guardrails-piper-" + Guid.NewGuid().ToString("N"));
        var engine = Engine(outDir);
        Assert.SkipWhen(engine.MissingFiles().Count > 0, "Faltan archivos de Piper: " + string.Join(", ", engine.MissingFiles()));

        try
        {
            var result = PipelineFactory.Create(tts: engine)
                .Run(new GenerationRequest("u-verificado", "Una historia romántica en una cabaña junto al mar"));

            Assert.Equal(Success, result.Status);
            Assert.StartsWith("/audios/", result.Audio!.Url);
            var file = Path.Combine(outDir, Path.GetFileName(result.Audio.Url));
            Assert.True(File.Exists(file));
            Assert.InRange(result.Audio.EstimatedDuration.TotalSeconds, 2, 300);
        }
        finally
        {
            if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);
        }
    }
}
