using System.Text;

namespace Voxium.Core.Audio;

/// <summary>Leitura/escrita de WAV (PCM 8/16/24/32 e IEEE float 32), mixado para mono.</summary>
public static class WavFile
{
    public static (float[] Samples, int SampleRate) ReadMono(string path)
    {
        using var fs = File.OpenRead(path);
        return ReadMono(fs);
    }

    public static (float[] Samples, int SampleRate) ReadMono(Stream s)
    {
        using var br = new BinaryReader(s, Encoding.ASCII, leaveOpen: true);
        if (new string(br.ReadChars(4)) != "RIFF") throw new InvalidDataException("não é RIFF");
        br.ReadInt32();
        if (new string(br.ReadChars(4)) != "WAVE") throw new InvalidDataException("não é WAVE");
        int format = 0, channels = 0, rate = 0, bits = 0;
        byte[]? data = null;
        while (s.Position + 8 <= s.Length)
        {
            string id = new(br.ReadChars(4));
            int size = br.ReadInt32();
            if (id == "fmt ")
            {
                format = br.ReadUInt16(); channels = br.ReadUInt16(); rate = br.ReadInt32();
                br.ReadInt32(); br.ReadUInt16(); bits = br.ReadUInt16();
                if (size > 16)
                {
                    var ext = br.ReadBytes(size - 16);
                    if (format == 0xFFFE && ext.Length >= 10) format = BitConverter.ToUInt16(ext, 8); // WAVE_FORMAT_EXTENSIBLE
                }
            }
            else if (id == "data") { data = br.ReadBytes(size); break; }
            else s.Seek(size + (size & 1), SeekOrigin.Current);
        }
        if (data == null || channels == 0) throw new InvalidDataException("WAV sem fmt/data");
        int bps = bits / 8, frames = data.Length / (bps * channels);
        var mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            double acc = 0;
            for (int c = 0; c < channels; c++)
            {
                int o = (f * channels + c) * bps;
                acc += format switch
                {
                    3 when bits == 32 => BitConverter.ToSingle(data, o),
                    1 when bits == 16 => BitConverter.ToInt16(data, o) / 32768.0,
                    1 when bits == 24 => ((data[o] | (data[o + 1] << 8) | (data[o + 2] << 16)) << 8 >> 8) / 8388608.0,
                    1 when bits == 32 => BitConverter.ToInt32(data, o) / 2147483648.0,
                    1 when bits == 8 => (data[o] - 128) / 128.0,
                    _ => throw new NotSupportedException($"WAV formato {format}/{bits} bits não suportado"),
                };
            }
            mono[f] = (float)(acc / channels);
        }
        return (mono, rate);
    }

    public static void WritePcm16(string path, ReadOnlySpan<float> samples, int sampleRate)
    {
        using var fs = File.Create(path);
        using var w = new WavWriter(fs, sampleRate);
        w.Write(samples);
    }
}

/// <summary>Escritor incremental de WAV PCM16 mono (gravação em tempo real).</summary>
public sealed class WavWriter : IDisposable
{
    private readonly Stream _s;
    private readonly BinaryWriter _w;
    private long _dataBytes;
    public int SampleRate { get; }
    public TimeSpan Duration => TimeSpan.FromSeconds(_dataBytes / 2.0 / SampleRate);

    public WavWriter(Stream s, int sampleRate)
    {
        _s = s; SampleRate = sampleRate;
        _w = new BinaryWriter(s, Encoding.ASCII, leaveOpen: true);
        _w.Write("RIFF"u8); _w.Write(0); _w.Write("WAVE"u8);
        _w.Write("fmt "u8); _w.Write(16); _w.Write((short)1); _w.Write((short)1);
        _w.Write(sampleRate); _w.Write(sampleRate * 2); _w.Write((short)2); _w.Write((short)16);
        _w.Write("data"u8); _w.Write(0);
    }

    public void Write(ReadOnlySpan<float> x)
    {
        foreach (var v in x)
        {
            float c = Math.Clamp(v, -1f, 1f);
            _w.Write((short)Math.Round(c * 32767));
        }
        _dataBytes += x.Length * 2L;
    }

    public void Dispose()
    {
        _w.Flush();
        if (_s.CanSeek)
        {
            _s.Seek(4, SeekOrigin.Begin); _w.Write((int)(36 + _dataBytes));
            _s.Seek(40, SeekOrigin.Begin); _w.Write((int)_dataBytes);
            _s.Seek(0, SeekOrigin.End);
        }
        _w.Dispose();
        _s.Dispose();
    }
}
