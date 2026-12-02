using System.Text;

namespace Guardrails.Core.Piper;

/// <summary>Lee la duración de un WAV PCM a partir de su cabecera (sin paquetes externos).</summary>
public static class WavInfo
{
    public static TimeSpan ReadDuration(string path)
    {
        using var stream = File.OpenRead(path);
        return ReadDuration(stream);
    }

    /// <summary>
    /// Formato RIFF: "RIFF" + tamaño + "WAVE", luego bloques (chunks) con id de 4 letras y tamaño.
    /// El bloque "fmt " trae bytes por segundo; el bloque "data" trae el tamaño del audio.
    /// duración = bytes de audio / bytes por segundo.
    /// </summary>
    public static TimeSpan ReadDuration(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        if (Id(reader) != "RIFF") throw new InvalidDataException("No es un archivo WAV (falta RIFF).");
        reader.ReadUInt32();
        if (Id(reader) != "WAVE") throw new InvalidDataException("No es un archivo WAV (falta WAVE).");

        uint byteRate = 0;
        while (stream.Position + 8 <= stream.Length)
        {
            var chunkId = Id(reader);
            var size = reader.ReadUInt32();

            if (chunkId == "fmt ")
            {
                reader.ReadUInt16();            // formato
                reader.ReadUInt16();            // canales
                reader.ReadUInt32();            // muestras por segundo
                byteRate = reader.ReadUInt32(); // bytes por segundo
                stream.Seek(size - 12, SeekOrigin.Current);
            }
            else if (chunkId == "data")
            {
                if (byteRate == 0) throw new InvalidDataException("WAV sin bloque fmt antes de data.");
                // Si el proceso se cortó, el tamaño declarado puede ser mayor que el real.
                var dataBytes = Math.Min(size, stream.Length - stream.Position);
                return TimeSpan.FromSeconds((double)dataBytes / byteRate);
            }
            else
            {
                stream.Seek(size + (size % 2), SeekOrigin.Current); // los chunks se alinean a 2 bytes
            }
        }
        throw new InvalidDataException("WAV sin bloque data.");
    }

    private static string Id(BinaryReader reader) => Encoding.ASCII.GetString(reader.ReadBytes(4));
}
