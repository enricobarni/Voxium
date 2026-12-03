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
    public int PrebufferFrames { get; init; }
    /// <summary>Fila máxima (quadros) antes de descartar o excesso mais antigo; 0 = sem limite.</summary>
    public int MaxQueuedFrames { get; init; }
    public long DroppedFrames { get; private set; }
    /// <summary>Menor ocupação da fila (quadros) na última janela de ~1 s: é o atraso que a fila soma ao áudio.</summary>
    public int QueueFloorFrames => Volatile.Read(ref _floor);
    private int _floor, _winMin = int.MaxValue, _winFrames;
    private bool _playing;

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
        int got = 0;
        if (MaxQueuedFrames > 0)
        {
            int excess = _ring.Count - (MaxQueuedFrames + frames);
            if (excess > 0) DroppedFrames += _ring.Skip(excess); // consumidor: seguro no anel SPSC
        }
        // piso da fila (antes de consumir), renovado a cada ~1 s de áudio entregue
        int q = _ring.Count;
        if (q < _winMin) _winMin = q;
        _winFrames += frames;
        if (_winFrames >= WaveFormat.SampleRate) { Volatile.Write(ref _floor, _winMin); _winMin = int.MaxValue; _winFrames = 0; }
        // Pré-buffer: só toca quando há um colchão acumulado; após underrun, volta a acumular.
        if (_playing || _ring.Count >= frames + PrebufferFrames)
        {
            _playing = true;
            got = _ring.Read(_mono.AsSpan(0, frames));
            Started = true;
        }
        if (got < frames)
        {
            Array.Clear(_mono, got, frames - got);
            if (_playing && got < frames) { Underruns++; _playing = false; }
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
