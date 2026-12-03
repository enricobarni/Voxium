using System.Collections.Concurrent;
using System.Diagnostics;
using Voxium.Core.Audio;
using Voxium.Core.Conversion;
using Voxium.Core.Dsp;
using Voxium.Core.Settings;

namespace Voxium.Audio;

/// <summary>Métricas instantâneas do pipeline (lidas pela UI a ~10 Hz).</summary>
public sealed record PipelineMetrics
{
    public double InputLevelDb { get; init; } = -120;
    public double OutputLevelDb { get; init; } = -120;
    public double InferenceMs { get; init; }
    public double InferenceP95Ms { get; init; }
    public double Rtf { get; init; }
    public double AlgorithmicLatencyMs { get; init; }
    public double OutputBufferMs { get; init; }
    public long Blocks { get; init; }
    public long SkippedSilentBlocks { get; init; }
    public long LateBlocks { get; init; }
    public bool GateOpen { get; init; }
    public bool Converting { get; init; }
}

/// <summary>
/// Pipeline de voz independente de dispositivos: entrada mono (qualquer taxa) → pré-processamento a 16 kHz →
/// conversor (ou bypass) → efeitos a 48 kHz → mixagem do soundboard → anéis de saída (microfone virtual e monitor).
/// Todas as chamadas de <see cref="Feed"/> devem vir da mesma thread (a thread de DSP).
/// </summary>
public sealed class VoicePipeline : IDisposable
{
    public const int OutRate = 48000;
    private readonly int _inRate;
    private readonly Resampler _to16, _to48;
    private readonly List<float> _fifo16 = new(), _fifo48 = new();
    private bool _backlog;
    private double _heldMs; // espera do hold no bloco atual (fora da métrica de processamento)
    private readonly float[] _tmp16, _tmp48;
    private IVoiceConverter? _conv;
    private IVoiceConverter? _pendingConv;
    private bool _pendingSet;
    private readonly object _swapLock = new();
    private readonly Biquad _hpf = Biquad.HighPass(16000, 80);
    private readonly NoiseGate _gate = new(16000);
    private readonly Biquad _bass = Biquad.LowShelf(OutRate, 200, 0);
    private readonly Biquad _treble = Biquad.HighShelf(OutRate, 4000, 0);
    private readonly Reverb _reverb = new(OutRate);
    private double _bassDb = double.NaN, _trebleDb = double.NaN;
    private float _inGain = 1, _outGain = 1;
    private bool _wasConverting;
    private float _talk = 1f;
    private int _blockMs;
    private readonly List<double> _recentMs = new();
    private readonly List<double> _voicedMs = new(); // tempos de blocos com inferência (para o atraso constante)
    private readonly List<(float[] data, int pos, bool monitorOnly)> _sounds = new();
    private readonly ConcurrentQueue<(float[] data, bool monitorOnly)> _newSoundsEx = new();
    private volatile bool _stopSounds;
    private WavWriter? _recorder;
    private readonly object _recLock = new();
    private long _blocks, _skipped, _late;

    public RingBuffer Output { get; } = new(OutRate * 4);
    public RingBuffer Monitor { get; } = new(OutRate * 4);
    public volatile bool ConversionEnabled = true;
    public volatile bool MonitorEnabled;
    /// <summary>Push-to-talk: quando false, a voz não vai ao microfone virtual (o soundboard continua).</summary>
    public volatile bool TalkGate = true;
    private volatile int _f0 = -1;
    /// <summary>Método de F0 pedido pela UI; aplicado pela thread DSP no próximo bloco (null = manter o do conversor).</summary>
    public F0Method? F0 { get => _f0 < 0 ? null : (F0Method)_f0; set => _f0 = value is { } v ? (int)v : -1; }
    public EffectSettings Effects { get; set; } = new();
    public PipelineMetrics Metrics { get; private set; } = new();
    public Exception? LastError { get; private set; }

    public VoicePipeline(int inputRate, int blockMs = 300)
    {
        _inRate = inputRate; _blockMs = blockMs;
        _to16 = new Resampler(inputRate, 16000);
        _to48 = new Resampler(inputRate, OutRate);
        _tmp16 = new float[_to16.MaxOutput(inputRate)];
        _tmp48 = new float[_to48.MaxOutput(inputRate)];
    }

    public IVoiceConverter? Converter => _conv;

    /// <summary>Troca o conversor no próximo limite de bloco (thread-safe). O antigo é descartado pela thread de DSP.</summary>
    public void SetConverter(IVoiceConverter? conv)
    {
        lock (_swapLock) { _pendingConv = conv; _pendingSet = true; }
    }

    public void PlaySound(float[] samples48k, bool monitorOnly = false) => _newSoundsEx.Enqueue((samples48k, monitorOnly));
    public void StopSounds() => _stopSounds = true;
    public bool IsRecording { get { lock (_recLock) return _recorder != null; } }

    public void StartRecording(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var w = new WavWriter(File.Create(path), OutRate);
        lock (_recLock) { _recorder?.Dispose(); _recorder = w; }
    }

    public TimeSpan StopRecording()
    {
        lock (_recLock)
        {
            var r = _recorder; _recorder = null;
            if (r == null) return TimeSpan.Zero;
            var d = r.Duration; r.Dispose(); return d;
        }
    }

    /// <summary>Alimenta áudio capturado (mono, taxa de entrada). Processa todos os blocos completos.</summary>
    public void Feed(ReadOnlySpan<float> mono)
    {
        int pos = 0;
        while (pos < mono.Length)
        {
            int n = Math.Min(mono.Length - pos, _inRate / 10);
            var chunk = mono.Slice(pos, n);
            int a = _to16.Process(chunk, _tmp16); for (int i = 0; i < a; i++) _fifo16.Add(_tmp16[i]);
            int b = _to48.Process(chunk, _tmp48); for (int i = 0; i < b; i++) _fifo48.Add(_tmp48[i]);
            pos += n;
        }
        ApplyPendingConverter();
        while (true)
        {
            int b16 = _conv?.InputBlockSamples ?? _blockMs * 16;
            int b48 = b16 * 3;
            if (_fifo16.Count < b16 || _fifo48.Count < b48) break;
            var blk16 = _fifo16.GetRange(0, b16).ToArray(); _fifo16.RemoveRange(0, b16);
            var blk48 = _fifo48.GetRange(0, b48).ToArray(); _fifo48.RemoveRange(0, b48);
            _backlog = _fifo16.Count >= b16; // já há outro bloco inteiro esperando: atrasado, não segurar
            try { ProcessBlock(blk16, blk48); }
            catch (Exception e)
            {   // falha de inferência não pode derrubar o áudio: cai para bypass e registra
                LastError = e;
                ConversionEnabled = false;
                Output.Write(blk48);
            }
        }
    }

    private void ApplyPendingConverter()
    {
        IVoiceConverter? old = null;
        lock (_swapLock)
        {
            if (!_pendingSet) return;
            old = _conv; _conv = _pendingConv; _pendingConv = null; _pendingSet = false;
        }
        if (old != null && !ReferenceEquals(old, _conv)) old.Dispose();
        _voicedMs.Clear(); // tempos do modelo anterior não valem para o novo
        _fifo16.Clear(); _fifo48.Clear(); // alinhamento novo de blocos
        if (_conv != null) _blockMs = _conv.Config.BlockMs;
    }

    private double HoldMs()
    {
        if (_voicedMs.Count == 0) return 0;
        var s = _voicedMs.OrderBy(v => v).ToArray();
        // p95 sem cair no máximo absoluto (um pico isolado de GC/CPU não deve fixar o atraso por 20 blocos)
        int i = Math.Clamp((int)Math.Ceiling(s.Length * 0.95) - 2, 0, s.Length - 1);
        return Math.Min(s[i], _blockMs * 0.9);
    }

    /// <summary>Espera (sem CPU) até o atraso de entrega comum a todos os blocos convertidos.</summary>
    private void HoldUntil(Stopwatch sw)
    {
        if (_backlog) return; // recuperar atraso acumulado (pico de CPU/GC) tem prioridade sobre a fase constante
        double t0 = sw.Elapsed.TotalMilliseconds, left = HoldMs() - t0;
        if (left > 1) Thread.Sleep(TimeSpan.FromMilliseconds(left));
        _heldMs = sw.Elapsed.TotalMilliseconds - t0;
    }

    private void UpdateEffects()
    {
        var e = Effects;
        if (e.BassDb != _bassDb) { _bass.SetLowShelf(OutRate, 200, e.BassDb); _bassDb = e.BassDb; }
        if (e.TrebleDb != _trebleDb) { _treble.SetHighShelf(OutRate, 4000, e.TrebleDb); _trebleDb = e.TrebleDb; }
        _reverb.Wet = (float)Math.Clamp(e.ReverbWet, 0, 1);
        _gate.Enabled = e.NoiseGate;
        _gate.ThresholdDb = e.GateThresholdDb;
    }

    private void ProcessBlock(float[] blk16, float[] blk48)
    {
        var sw = Stopwatch.StartNew();
        _heldMs = 0;
        UpdateEffects();
        var e = Effects;
        float inGain = AudioMath.DbToLinear(e.InputGainDb), outGain = AudioMath.DbToLinear(e.OutputGainDb);

        AudioMath.RampGain(blk16, _inGain, inGain);
        AudioMath.RampGain(blk48, _inGain, inGain);
        _inGain = inGain;
        double inLevel = AudioMath.LinearToDb(AudioMath.Rms(blk48));
        _hpf.Process(blk16);
        bool voiced = _gate.Process(blk16);

        var conv = _conv;
        bool converting = ConversionEnabled && conv != null;
        float[] out48 = new float[blk48.Length];
        if (conv != null)
        {
            var f0 = F0 ?? conv.Params.F0Method;
            if (conv.Params.PitchSemitones != e.PitchSemitones || conv.Params.F0Method != f0)
                conv.Params = conv.Params with { PitchSemitones = e.PitchSemitones, F0Method = f0 }; // só esta thread escreve Params
            var wet = new float[conv.OutputBlockSamples];
            if (converting || _wasConverting)
            {
                if (voiced)
                {
                    conv.Process(blk16, wet);
                    _voicedMs.Add(sw.Elapsed.TotalMilliseconds);
                    if (_voicedMs.Count > 20) _voicedMs.RemoveAt(0);
                    HoldUntil(sw); // fase de entrega constante: a variação da inferência não chega à saída
                }
                else
                {
                    conv.PushSilence(blk16, wet); _skipped++;
                    // Atraso constante: um bloco com voz sai ~1 inferência depois do fim do bloco; se o silencioso
                    // saísse na hora, na volta da fala o intervalo entre saídas seria bloco + inferência e a fila
                    // esvaziaria (corte audível). Segura até o p95 recente das inferências — espera, sem custo de CPU.
                    HoldUntil(sw);
                }
            }
            else conv.PushSilence(blk16, wet); // mantém o contexto atualizado mesmo em bypass
            int n = Math.Min(out48.Length, wet.Length);
            if (converting && _wasConverting) Array.Copy(wet, out48, n);
            else if (converting != _wasConverting)
            {   // transição suave entre voz convertida e voz original (crossfade de um bloco)
                for (int i = 0; i < n; i++)
                {
                    float t = (i + 0.5f) / n, fadeIn = converting ? t : 1 - t;
                    out48[i] = wet[i] * fadeIn + blk48[i] * (1 - fadeIn);
                }
            }
            else Array.Copy(blk48, out48, out48.Length);
        }
        else Array.Copy(blk48, out48, out48.Length);
        _wasConverting = converting;

        _bass.Process(out48);
        _treble.Process(out48);
        _reverb.Process(out48);
        AudioMath.RampGain(out48, _outGain, outGain);
        _outGain = outGain;

        if (!TalkGate) AudioMath.RampGain(out48, _talk, 0f); else if (_talk < 1f) AudioMath.RampGain(out48, _talk, 1f);
        _talk = TalkGate ? 1f : 0f;

        // soundboard
        if (_stopSounds)
        {   // descarta também os sons enfileirados que ainda não começaram
            _sounds.Clear();
            while (_newSoundsEx.TryDequeue(out _)) { }
            _stopSounds = false;
        }
        while (_newSoundsEx.TryDequeue(out var s)) _sounds.Add((s.data, 0, s.monitorOnly));
        var monitorMix = new float[out48.Length];
        float sbVol = (float)Math.Clamp(e.SoundboardVolume, 0, 2);
        for (int k = _sounds.Count - 1; k >= 0; k--)
        {
            var (data, p, monOnly) = _sounds[k];
            int n = Math.Min(out48.Length, data.Length - p);
            var span = data.AsSpan(p, n);
            if (!monOnly) AudioMath.MixInto(out48, span, sbVol);
            else AudioMath.MixInto(monitorMix, span, sbVol);
            p += n;
            if (p >= data.Length) _sounds.RemoveAt(k); else _sounds[k] = (data, p, monOnly);
        }
        AudioMath.SoftClip(out48);

        Output.Write(out48);
        if (MonitorEnabled)
        {
            float mv = (float)Math.Clamp(e.MonitorVolume, 0, 1.5);
            for (int i = 0; i < out48.Length; i++) monitorMix[i] += out48[i] * mv;
        }
        AudioMath.SoftClip(monitorMix);
        Monitor.Write(monitorMix);
        lock (_recLock) _recorder?.Write(out48);

        double ms = sw.Elapsed.TotalMilliseconds - _heldMs; // processamento, sem a espera do hold
        _blocks++;
        if (ms > _blockMs) _late++;
        _recentMs.Add(conv?.LastTimings.TotalMs ?? ms);
        if (_recentMs.Count > 50) _recentMs.RemoveAt(0);
        var sorted = _recentMs.OrderBy(v => v).ToList();
        Metrics = new PipelineMetrics
        {
            InputLevelDb = inLevel,
            OutputLevelDb = AudioMath.LinearToDb(AudioMath.Rms(out48)),
            InferenceMs = ms,
            InferenceP95Ms = sorted[(int)(sorted.Count * 0.95)],
            Rtf = sorted[sorted.Count / 2] / Math.Max(1, _blockMs),
            AlgorithmicLatencyMs = converting ? conv!.Config.AlgorithmicLatencyMs : _blockMs,
            OutputBufferMs = Output.Count * 1000.0 / OutRate,
            Blocks = _blocks, SkippedSilentBlocks = _skipped, LateBlocks = _late,
            GateOpen = voiced, Converting = converting,
        };
    }

    public void Dispose()
    {
        StopRecording();
        _conv?.Dispose();
        lock (_swapLock) { _pendingConv?.Dispose(); _pendingConv = null; }
    }
}
