using System.Runtime.InteropServices;
#pragma warning disable CS0618 // WasapiOut/WasapiCapture: migração para WasapiPlayer/WasapiRecorder no ROADMAP
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Voxium.Core.Conversion;
using Voxium.Core.Dsp;
using Voxium.Core.Settings;
using Voxium.Core.Voices;
using Voxium.Inference;

namespace Voxium.Audio;

public enum EngineState { Stopped, Loading, Running, Error }

public sealed record EngineOptions
{
    public string? InputDeviceId { get; init; }
    public string? OutputDeviceId { get; init; }
    public string? MonitorDeviceId { get; init; }
    public string ModelsDir { get; init; } = "models";
    public InferenceBackend Backend { get; init; } = InferenceBackend.Cpu;
    public int Threads { get; init; } = 4;
    public StreamingConfig Streaming { get; init; } = new();
    public F0Method F0 { get; init; } = F0Method.Rmvpe;
    public int CaptureBufferMs { get; init; } = 20;
    public int RenderLatencyMs { get; init; } = 40;
    /// <summary>Folga da fila de saída contra a variação do tempo de inferência: ao (re)começar, a saída espera este
    /// tempo com dados já na fila antes de tocar. Mais folga = menos cortes, mais latência.</summary>
    public int JitterBufferMs { get; init; } = 80;
    /// <summary>Não envia áudio ao dispositivo de saída (útil em testes); a cadeia continua rodando.</summary>
    public bool MuteOutput { get; init; }
    /// <summary>Em vez do microfone, toca este arquivo (em loop, 1 s de silêncio entre repetições) em ritmo de
    /// tempo real. Usado em testes ponta a ponta e demonstrações.</summary>
    public string? InputFile { get; init; }
}

/// <summary>
/// Motor de tempo real: captura WASAPI → thread "Voxium DSP" (MMCSS Pro Audio) → <see cref="VoicePipeline"/> →
/// WASAPI no dispositivo de saída (microfone virtual) e, opcionalmente, no monitor (fone).
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private WasapiCapture? _capture;
    private Thread? _feeder;
    private long _feedStart;
    /// <summary>Instante (Stopwatch.GetTimestamp) em que a entrada por arquivo entregou o primeiro quadro; 0 = ainda não.</summary>
    public long FeedStartTimestamp => Interlocked.Read(ref _feedStart);
    private WasapiOut? _out, _mon;
    private RingWaveProvider? _outProv, _monProv;
    private RingBuffer? _captureRing;
    private Thread? _dsp;
    private volatile bool _running;
    private readonly AutoResetEvent _dataReady = new(false);
    private SharedModels? _shared;
    private (InferenceBackend Backend, int Threads) _sharedKey;
    private readonly object _life = new();
    private volatile bool _disposed;
    private Task? _loadTask;
    private readonly List<Task> _creates = new(); // todas as criações de conversor em andamento (lock _creates)
    private EngineOptions _opt = new();
    private int _captureRate;
    private OutputBridge? _outBridge, _monBridge;
    private ConversionParams _params = new();

    public VoicePipeline? Pipeline { get; private set; }
    public EngineState State { get; private set; } = EngineState.Stopped;
    public string Status { get; private set; } = "parado";
    public string? CurrentVoiceKey { get; private set; }
    public string BackendName => _shared?.Factory.Name ?? "-";
    public event Action<string>? StatusChanged;
    public long OutputUnderruns => _outProv?.Underruns ?? 0;
    public long CaptureOverruns => _captureRing?.Overruns ?? 0;
    /// <summary>Buffers de captura e de renderização WASAPI.</summary>
    public double DeviceLatencyMs => _opt.CaptureBufferMs + _opt.RenderLatencyMs;
    /// <summary>Atraso medido da fila de saída (piso de ocupação na última ~1 s).</summary>
    public double OutputQueueMs => _outProv is { } p ? p.QueueFloorFrames * 1000.0 / p.WaveFormat.SampleRate : 0;

    /// <summary>
    /// Latência ponta a ponta estimada: bloco + janelas (algorítmica) + inferência p95 + fila de saída medida +
    /// buffers de dispositivo. Validada contra medição real pelo cabo virtual (teste VirtualCableEndToEndTests).
    /// </summary>
    public double EstimatedLatencyMs(PipelineMetrics m) => m.AlgorithmicLatencyMs + m.InferenceP95Ms + OutputQueueMs + DeviceLatencyMs;

    private void SetStatus(EngineState s, string msg) { State = s; Status = msg; StatusChanged?.Invoke(msg); }

    public void Start(EngineOptions opt)
    {
        lock (_life) StartCore(opt);
    }

    private void StartCore(EngineOptions opt)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        StopCore();
        WaitPending();
        // Backend/threads mudaram: as sessões ONNX precisam ser recriadas (a thread DSP já terminou em StopCore).
        if (_shared != null && _sharedKey != (opt.Backend, opt.Threads))
        {
            if (_leakedPipelines == 0) _shared.Dispose();
            _shared = null;
        }
        _opt = opt;
        Interlocked.Exchange(ref _feedStart, 0);
        if (opt.InputFile != null)
        {
            var src = SoundLoader.Load48kMono(opt.InputFile, maxSeconds: 600);
            _captureRate = VoicePipeline.OutRate;
            _captureRing = new RingBuffer(_captureRate * 2);
            Pipeline = new VoicePipeline(_captureRate, opt.Streaming.BlockMs);
            var ring = _captureRing;
            _feeder = new Thread(() => FeedFile(src, ring)) { Name = "Voxium file input", IsBackground = true };
        }
        else
        {
            var inDev = AudioDevices.Open(opt.InputDeviceId, capture: true);
            var cap = new WasapiCapture(inDev, true, opt.CaptureBufferMs);
            _capture = cap;
            _captureRate = cap.WaveFormat.SampleRate;
            _captureRing = new RingBuffer(_captureRate * 2);
            Pipeline = new VoicePipeline(_captureRate, opt.Streaming.BlockMs);
            var monoBuf = new float[_captureRate];
            var ring = _captureRing;
            cap.DataAvailable += (_, e) =>
            {
                int n = AudioDevices.ToMono(e.BufferSpan.Slice(0, e.BytesRecorded), cap.WaveFormat, monoBuf);
                ring.Write(monoBuf.AsSpan(0, n));
                _dataReady.Set();
            };
            cap.RecordingStopped += (_, e) => { if (e.Exception != null && _running) SetStatus(EngineState.Error, $"captura parou: {e.Exception.Message}"); };
        }

        var outDev = AudioDevices.Open(opt.OutputDeviceId, capture: false);
        (_out, _outProv, _outBridge) = OpenOutput(outDev, Pipeline.Output, opt.RenderLatencyMs, opt.Streaming.BlockMs, opt.JitterBufferMs);
        _outProv.Muted = opt.MuteOutput;
        string? monitorError = null;
        if (opt.MonitorDeviceId != null)
        {
            try
            {
                var monDev = AudioDevices.Open(opt.MonitorDeviceId, capture: false);
                (_mon, _monProv, _monBridge) = OpenOutput(monDev, Pipeline.Monitor, opt.RenderLatencyMs, opt.Streaming.BlockMs, opt.JitterBufferMs);
            }
            catch (Exception e) { monitorError = e.Message; _mon = null; _monProv = null; _monBridge = null; } // monitor é opcional
        }

        _running = true;
        _dsp = new Thread(DspLoop) { Name = "Voxium DSP", IsBackground = true, Priority = ThreadPriority.Highest };
        _dsp.Start();
        _capture?.StartRecording();
        _feeder?.Start();
        _out.Play();
        _mon?.Play();
        SetStatus(EngineState.Loading, "carregando modelos…");
        _loadTask = Task.Run(() =>
        {
            try
            {
                if (_shared == null)
                {
                    var shared = new SharedModels(new OrtSessionFactory(opt.Backend, opt.Threads), opt.ModelsDir);
                    if (_disposed) { shared.Dispose(); return; }
                    _shared = shared; _sharedKey = (opt.Backend, opt.Threads);
                }
                SetStatus(EngineState.Running, monitorError == null ? "pronto" : $"pronto (monitor indisponível: {monitorError})");
            }
            catch (Exception e) { SetStatus(EngineState.Error, $"falha ao carregar modelos: {e.Message}"); }
        });
    }

    /// <summary>Entrega o arquivo ao anel de captura em blocos de 10 ms, cadenciado pelo relógio real.</summary>
    private void FeedFile(float[] src, RingBuffer ring)
    {
        int chunk = _captureRate / 100, gap = _captureRate; // 10 ms; 1 s de silêncio entre repetições
        var period = new float[src.Length + gap];
        src.CopyTo(period, 0);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Interlocked.Exchange(ref _feedStart, System.Diagnostics.Stopwatch.GetTimestamp());
        long sent = 0;
        while (_running)
        {
            long due = (long)(sw.Elapsed.TotalSeconds * _captureRate);
            while (sent + chunk <= due && _running)
            {
                int pos = (int)(sent % period.Length);
                int n = Math.Min(chunk, period.Length - pos);
                ring.Write(period.AsSpan(pos, n));
                sent += n;
            }
            _dataReady.Set();
            Thread.Sleep(5);
        }
    }

    /// <summary>Espera cargas de modelo/conversor em andamento (rodam no pool, sem contexto de UI).</summary>
    private void WaitPending()
    {
        try { _loadTask?.Wait(TimeSpan.FromSeconds(60)); } catch { }
        Task[] pending;
        lock (_creates) { _creates.RemoveAll(t => t.IsCompleted); pending = _creates.ToArray(); }
        try { Task.WaitAll(pending, TimeSpan.FromSeconds(60)); } catch { }
    }

    /// <summary>Adapta o anel de 48 kHz do pipeline à taxa/canais do dispositivo de saída.</summary>
    private sealed class OutputBridge(RingBuffer source48, int deviceRate)
    {
        public readonly RingBuffer DeviceRing = new(deviceRate * 2);
        private readonly Resampler? _rs = deviceRate == VoicePipeline.OutRate ? null : new Resampler(VoicePipeline.OutRate, deviceRate);
        private readonly float[] _a = new float[VoicePipeline.OutRate], _b = new float[deviceRate * 2];
        public void Pump()
        {
            int n;
            while ((n = source48.Read(_a)) > 0)
            {
                if (_rs == null) DeviceRing.Write(_a.AsSpan(0, n));
                else DeviceRing.Write(_b.AsSpan(0, _rs.Process(_a.AsSpan(0, n), _b)));
            }
        }
    }

    private static (WasapiOut, RingWaveProvider, OutputBridge) OpenOutput(MMDevice dev, RingBuffer src48, int latencyMs, int blockMs, int jitterMs)
    {
        WaveFormat mix;
        using (var ac = dev.CreateAudioClient()) mix = ac.MixFormat;
        var bridge = new OutputBridge(src48, mix.SampleRate);
        // Relógios de captura e reprodução derivam: se a fila crescer além de 1,5 bloco (na taxa do dispositivo),
        // o próprio consumidor descarta o excesso (mantém o anel SPSC: só o consumidor move o índice de leitura).
        var prov = new RingWaveProvider(bridge.DeviceRing, mix.SampleRate, mix.Channels)
        {
            // a saída só começa jitterMs depois de haver dados: a fila fica com ~jitterMs de folga logo antes de cada
            // bloco novo (antes o pré-buffer era por contagem, satisfeito na hora por um bloco inteiro: folga ~0 e
            // qualquer inferência 20-40 ms mais lenta virava corte)
            PrebufferFrames = (int)(jitterMs * mix.SampleRate / 1000.0),
            // teto = 1 bloco + folga + 60 ms de margem para a deriva do atraso de entrega (p95 recente)
            MaxQueuedFrames = Math.Min(bridge.DeviceRing.Capacity / 2, (int)((blockMs + jitterMs + 60) * mix.SampleRate / 1000.0)),
        };
        var w = new WasapiOut(dev, AudioClientShareMode.Shared, true, latencyMs);
        w.Init(prov);
        return (w, prov, bridge);
    }

    private void DspLoop()
    {
        uint task = 0;
        IntPtr h = AvSetMmThreadCharacteristicsW("Pro Audio", ref task);
        var buf = new float[_captureRate];
        try
        {
            while (_running)
            {
                _dataReady.WaitOne(20);
                try
                {
                    int n;
                    while ((n = _captureRing!.Read(buf)) > 0) Pipeline!.Feed(buf.AsSpan(0, n));
                    _outBridge!.Pump();
                    _monBridge?.Pump();
                    if (Pipeline!.LastError is { } err && State != EngineState.Error)
                        SetStatus(EngineState.Error, $"conversão desativada após erro: {err.Message}");
                }
                catch (Exception e)
                {   // uma falha inesperada não pode derrubar o processo nem girar em loop quente
                    if (State != EngineState.Error) SetStatus(EngineState.Error, $"erro no processamento de áudio: {e.Message}");
                    Thread.Sleep(50);
                }
            }
        }
        finally { if (h != IntPtr.Zero) AvRevertMmThreadCharacteristics(h); }
    }

    public ConversionParams Params
    {
        get => _params;
        set { _params = value; if (Pipeline is { } p) p.F0 = value.F0Method; }
    }

    /// <summary>Carrega (em segundo plano) e ativa uma voz. Retorna quando o conversor está pronto.</summary>
    public async Task SelectVoiceAsync(VoiceEntry voice)
    {
        while (State == EngineState.Loading) await Task.Delay(50);
        if (_shared == null || Pipeline == null) throw new InvalidOperationException(Status);
        var shared = _shared; var pipeline = Pipeline; var cfg = _opt.Streaming;
        Task<RvcStreamingConverter> create;
        lock (_creates)
        {
            create = Task.Run(() =>
            {
                var c = RvcStreamingConverter.Create(shared, voice.Model, cfg);
                try { c.WarmUp(); } // fora da thread de áudio: o 1º bloco real não sai lento nem fixa a fase da saída
                catch { c.Dispose(); throw; } // não vaza a sessão ONNX se o modelo falhar já no aquecimento
                return c;
            });
            _creates.Add(create); // Start/Dispose esperam todas antes de liberar as sessões compartilhadas
        }
        var conv = await create;
        // preserva o F0 escolhido na UI desde o último Start (pipeline.F0); senão, o das opções
        var f0 = pipeline.F0 ?? _opt.F0;
        conv.Params = new ConversionParams { SpeakerId = voice.SpeakerId, F0Method = f0 };
        lock (_life)
        {
            // o engine pode ter sido reiniciado/descartado enquanto o conversor era criado
            if (_disposed || !ReferenceEquals(pipeline, Pipeline)) { conv.Dispose(); return; }
            _params = conv.Params;
            pipeline.F0 = f0;
            pipeline.SetConverter(conv);
        }
        CurrentVoiceKey = voice.Key;
        SetStatus(EngineState.Running, $"voz: {voice.DisplayName}");
    }

    public void Stop()
    {
        lock (_life) StopCore();
    }

    private void StopCore()
    {
        _running = false;
        _dataReady.Set();
        try { _capture?.StopRecording(); } catch { }
        // A thread de DSP pode estar no meio de uma inferência (segundos sob carga). Só liberamos recursos
        // nativos (sessões ONNX) depois de confirmar que ela terminou — liberar antes causa access violation.
        bool dspExited = _dsp == null || _dsp.Join(TimeSpan.FromSeconds(30));
        _dsp = null;
        _capture?.Dispose(); _capture = null;
        if (_feeder is { IsAlive: true } feeder) feeder.Join(1000); // pode nunca ter iniciado se StartCore falhou
        _feeder = null;
        _out?.Stop(); _out?.Dispose(); _out = null;
        _mon?.Stop(); _mon?.Dispose(); _mon = null;
        if (dspExited) Pipeline?.Dispose();
        else _leakedPipelines++; // preferimos vazar memória a derrubar o processo
        Pipeline = null;
        CurrentVoiceKey = null;
        if (State != EngineState.Error) SetStatus(EngineState.Stopped, "parado");
    }

    private int _leakedPipelines;

    public void Dispose()
    {
        lock (_life)
        {
            if (_disposed) return;
            _disposed = true;
            StopCore();
            WaitPending(); // não liberar sessões enquanto um conversor/modelo ainda está sendo criado
        }
        if (_leakedPipelines == 0) _shared?.Dispose(); // compartilhado com um pipeline possivelmente ainda ativo
        _shared = null;
        _dataReady.Dispose();
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);
    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
}
