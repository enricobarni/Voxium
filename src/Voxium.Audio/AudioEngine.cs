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
    /// <summary>Não envia áudio ao dispositivo de saída (útil em testes); a cadeia continua rodando.</summary>
    public bool MuteOutput { get; init; }
}

/// <summary>
/// Motor de tempo real: captura WASAPI → thread "Voxium DSP" (MMCSS Pro Audio) → <see cref="VoicePipeline"/> →
/// WASAPI no dispositivo de saída (microfone virtual) e, opcionalmente, no monitor (fone).
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private WasapiCapture? _capture;
    private WasapiOut? _out, _mon;
    private RingWaveProvider? _outProv, _monProv;
    private RingBuffer? _captureRing;
    private Thread? _dsp;
    private volatile bool _running;
    private readonly AutoResetEvent _dataReady = new(false);
    private SharedModels? _shared;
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
    public double DeviceLatencyMs => _opt.CaptureBufferMs + _opt.RenderLatencyMs + 50; // + pré-buffer

    private void SetStatus(EngineState s, string msg) { State = s; Status = msg; StatusChanged?.Invoke(msg); }

    public void Start(EngineOptions opt)
    {
        Stop();
        _opt = opt;
        var inDev = AudioDevices.Open(opt.InputDeviceId, capture: true);
        _capture = new WasapiCapture(inDev, true, opt.CaptureBufferMs);
        _captureRate = _capture.WaveFormat.SampleRate;
        _captureRing = new RingBuffer(_captureRate * 2);
        Pipeline = new VoicePipeline(_captureRate, opt.Streaming.BlockMs);
        var monoBuf = new float[_captureRate];
        _capture.DataAvailable += (_, e) =>
        {
            int n = AudioDevices.ToMono(e.BufferSpan.Slice(0, e.BytesRecorded), _capture.WaveFormat, monoBuf);
            _captureRing.Write(monoBuf.AsSpan(0, n));
            _dataReady.Set();
        };
        _capture.RecordingStopped += (_, e) => { if (e.Exception != null && _running) SetStatus(EngineState.Error, $"captura parou: {e.Exception.Message}"); };

        var outDev = AudioDevices.Open(opt.OutputDeviceId, capture: false);
        (_out, _outProv, _outBridge) = OpenOutput(outDev, Pipeline.Output, opt.RenderLatencyMs);
        _outProv.Muted = opt.MuteOutput;
        if (opt.MonitorDeviceId != null)
        {
            var monDev = AudioDevices.Open(opt.MonitorDeviceId, capture: false);
            (_mon, _monProv, _monBridge) = OpenOutput(monDev, Pipeline.Monitor, opt.RenderLatencyMs);
        }

        _running = true;
        _dsp = new Thread(DspLoop) { Name = "Voxium DSP", IsBackground = true, Priority = ThreadPriority.Highest };
        _dsp.Start();
        _capture.StartRecording();
        _out.Play();
        _mon?.Play();
        SetStatus(EngineState.Loading, "carregando modelos…");
        Task.Run(() =>
        {
            try
            {
                _shared ??= new SharedModels(new OrtSessionFactory(opt.Backend, opt.Threads), opt.ModelsDir);
                SetStatus(EngineState.Running, "pronto");
            }
            catch (Exception e) { SetStatus(EngineState.Error, $"falha ao carregar modelos: {e.Message}"); }
        });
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

    private static (WasapiOut, RingWaveProvider, OutputBridge) OpenOutput(MMDevice dev, RingBuffer src48, int latencyMs)
    {
        WaveFormat mix;
        using (var ac = dev.CreateAudioClient()) mix = ac.MixFormat;
        var bridge = new OutputBridge(src48, mix.SampleRate);
        var prov = new RingWaveProvider(bridge.DeviceRing, mix.SampleRate, mix.Channels) { PrebufferFrames = mix.SampleRate / 20 }; // 50 ms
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
                int n;
                while ((n = _captureRing!.Read(buf)) > 0) Pipeline!.Feed(buf.AsSpan(0, n));
                LimitLatency(_outBridge);
                LimitLatency(_monBridge);
                _outBridge!.Pump();
                _monBridge?.Pump();
                if (Pipeline!.LastError is { } err && State != EngineState.Error)
                    SetStatus(EngineState.Error, $"conversão desativada após erro: {err.Message}");
            }
        }
        finally { if (h != IntPtr.Zero) AvRevertMmThreadCharacteristics(h); }
    }

    /// <summary>Relógios de captura e reprodução derivam; se a fila de saída crescer além de 1,5 bloco, descarta o excesso.</summary>
    private void LimitLatency(OutputBridge? b)
    {
        if (b == null) return;
        int max = (int)(b.DeviceRing.Capacity / 2.0);
        int limit = Math.Min(max, (int)(_opt.Streaming.BlockMs * 1.5 * VoicePipeline.OutRate / 1000));
        int excess = b.DeviceRing.Count - limit;
        if (excess > 0) b.DeviceRing.Skip(excess);
    }

    public ConversionParams Params
    {
        get => _params;
        set { _params = value; if (Pipeline?.Converter is { } c) c.Params = c.Params with { SpeakerId = value.SpeakerId, F0Method = value.F0Method }; }
    }

    /// <summary>Carrega (em segundo plano) e ativa uma voz. Retorna quando o conversor está pronto.</summary>
    public async Task SelectVoiceAsync(VoiceEntry voice)
    {
        while (State == EngineState.Loading) await Task.Delay(50);
        if (_shared == null || Pipeline == null) throw new InvalidOperationException(Status);
        var conv = await Task.Run(() => RvcStreamingConverter.Create(_shared, voice.Model, _opt.Streaming));
        conv.Params = new ConversionParams { SpeakerId = voice.SpeakerId, F0Method = _opt.F0 };
        _params = conv.Params;
        Pipeline.SetConverter(conv);
        CurrentVoiceKey = voice.Key;
        SetStatus(EngineState.Running, $"voz: {voice.DisplayName}");
    }

    public void Stop()
    {
        _running = false;
        _dataReady.Set();
        try { _capture?.StopRecording(); } catch { }
        // A thread de DSP pode estar no meio de uma inferência (segundos sob carga). Só liberamos recursos
        // nativos (sessões ONNX) depois de confirmar que ela terminou — liberar antes causa access violation.
        bool dspExited = _dsp == null || _dsp.Join(TimeSpan.FromSeconds(30));
        _dsp = null;
        _capture?.Dispose(); _capture = null;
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
        Stop();
        if (_leakedPipelines == 0) _shared?.Dispose(); // compartilhado com um pipeline possivelmente ainda ativo
        _shared = null;
        _dataReady.Dispose();
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);
    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
}
