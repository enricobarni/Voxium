using System.Runtime.InteropServices;
using NAudio.Wave;
using Voxium.Core.Dsp;

namespace Voxium.Audio;

/// <summary>Fonte para WasapiOut: lê um anel mono e entrega float32 intercalado nos canais do dispositivo.</summary>
public sealed class RingWaveProvider : IWaveProvider
{
    private readonly RingBuffer _ring;
    private float[] _mono = new float[4096];
    public WaveFormat WaveFormat { get; }
    public long Underruns { get; private set; }
    public bool Started { get; private set; }
    public volatile bool Muted;

    public RingWaveProvider(RingBuffer ring, int sampleRate, int channels)
    {
        _ring = ring;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
    }

    public int Read(Span<byte> buffer)
    {
        int ch = WaveFormat.Channels;
        var outF = MemoryMarshal.Cast<byte, float>(buffer);
        int frames = outF.Length / ch;
        if (_mono.Length < frames) _mono = new float[frames];
        int got = _ring.Read(_mono.AsSpan(0, frames));
        if (got > 0) Started = true;
        if (got < frames)
        {
            Array.Clear(_mono, got, frames - got);
            if (Started) Underruns++;
        }
        bool mute = Muted;
        for (int f = 0; f < frames; f++)
        {
            float v = mute ? 0 : _mono[f];
            for (int c = 0; c < ch; c++) outF[f * ch + c] = v;
        }
        return frames * ch * 4; // sempre entrega o buffer inteiro: WASAPI não pode parar por falta de dados
    }
}
