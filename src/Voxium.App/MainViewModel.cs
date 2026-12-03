using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;
using Voxium.Audio;
using Voxium.Core.Conversion;
using Voxium.Core.Settings;
using Voxium.Core.Voices;
using Voxium.Inference;

namespace Voxium.App;

public sealed class VoiceCardVm(VoiceEntry entry, int index) : ObservableObject
{
    public VoiceEntry Entry { get; } = entry;
    public string Name => Entry.DisplayName;
    public string Subtitle => (Entry.Model.Tags is { Length: > 0 } t ? string.Join(" · ", t) + " · " : "") +
                              $"RVC {Entry.Model.Version} · {Entry.Model.SampleRate / 1000} kHz";
    /// <summary>Primeira letra da primeira e da última palavra ("Voxium Base 3" → "V3").</summary>
    public string Initials
    {
        get
        {
            var w = Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return w.Length == 0 ? "?" : w.Length == 1 ? char.ToUpperInvariant(w[0][0]).ToString() : $"{char.ToUpperInvariant(w[0][0])}{char.ToUpperInvariant(w[^1][0])}";
        }
    }
    public double Hue => index * 47 % 360;
    private bool _selected;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

public sealed class SoundVm(SoundboardItem item) : ObservableObject
{
    public SoundboardItem Item { get; } = item;
    public string Name => Item.Name;
    public string Hotkey => Item.Hotkey ?? "";
}

public sealed record Choice<T>(T Value, string Label) { public override string ToString() => Label; }

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppSettings _s;
    private readonly AudioEngine _engine = new();
    private readonly VoiceLibrary _lib;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, float[]> _soundCache = new();
    private HotkeyManager? _hotkeys;
    private bool _restarting, _restartPending;

    public ObservableCollection<VoiceCardVm> Voices { get; } = new();
    public ICollectionView VoicesView { get; }
    public ObservableCollection<SoundVm> Sounds { get; } = new();
    public ObservableCollection<AudioDeviceInfo> InputDevices { get; } = new();
    public ObservableCollection<AudioDeviceInfo> OutputDevices { get; } = new();
    public ObservableCollection<AudioDeviceInfo> MonitorDevices { get; } = new();

    public IReadOnlyList<Choice<LatencyProfile>> Profiles { get; } =
    [
        new(LatencyProfile.LowLatency, "Baixa latência (bloco 200 ms)"),
        new(LatencyProfile.Balanced, "Equilibrado (bloco 300 ms)"),
        new(LatencyProfile.Quality, "Qualidade (bloco 500 ms)"),
    ];
    public IReadOnlyList<Choice<F0Method>> F0Methods { get; } =
    [
        new(F0Method.Rmvpe, "RMVPE — preciso (rede neural)"),
        new(F0Method.Yin, "YIN — leve (sem rede neural)"),
    ];
    public IReadOnlyList<Choice<InferenceBackend>> Backends { get; } =
    [
        new(InferenceBackend.Auto, "Automático"),
        new(InferenceBackend.Cpu, "CPU"),
        new(InferenceBackend.DirectML, "GPU (DirectML)"),
    ];

    public RelayCommand ToggleConversionCommand { get; }
    public RelayCommand SelectVoiceCommand { get; }
    public RelayCommand ImportVoiceCommand { get; }
    public RelayCommand AddSoundCommand { get; }
    public RelayCommand PlaySoundCommand { get; }
    public RelayCommand RemoveSoundCommand { get; }
    public RelayCommand StopSoundsCommand { get; }
    public RelayCommand RecordCommand { get; }
    public RelayCommand OpenRecordingsCommand { get; }
    public RelayCommand CalibrateCommand { get; }
    public RelayCommand RefreshDevicesCommand { get; }

    public MainViewModel()
    {
        _s = SettingsStore.Load();
        _lib = new VoiceLibrary(Path.Combine(App.ModelsDir, "voices"));
        VoicesView = CollectionViewSource.GetDefaultView(Voices);
        VoicesView.Filter = o => string.IsNullOrWhiteSpace(_search) || ((VoiceCardVm)o).Name.Contains(_search, StringComparison.OrdinalIgnoreCase);

        ToggleConversionCommand = new(() => ConversionEnabled = !ConversionEnabled);
        SelectVoiceCommand = new(p => { if (p is VoiceCardVm v) _ = SelectVoice(v); });
        ImportVoiceCommand = new(ImportVoice);
        AddSoundCommand = new(AddSound);
        PlaySoundCommand = new(p => { if (p is SoundVm s) PlaySound(s.Item); });
        RemoveSoundCommand = new(p => { if (p is SoundVm s) { Sounds.Remove(s); _s.Soundboard.Remove(s.Item); Save(); RegisterHotkeys(); } });
        StopSoundsCommand = new(() => _engine.Pipeline?.StopSounds());
        RecordCommand = new(ToggleRecording);
        OpenRecordingsCommand = new(() => { Directory.CreateDirectory(RecordingsFolder); Process.Start("explorer.exe", RecordingsFolder); });
        CalibrateCommand = new(_ => _ = Calibrate(), _ => !Calibrating);
        RefreshDevicesCommand = new(() => { LoadDevices(); _ = Restart(); });

        LoadVoices();
        foreach (var it in _s.Soundboard) Sounds.Add(new SoundVm(it));
        LoadDevices();
        _engine.StatusChanged += msg => Application.Current?.Dispatcher.BeginInvoke(() => Status = msg);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Tick(), Application.Current!.Dispatcher);
        _timer.Start();
    }

    // ---------- ciclo de vida ----------
    public void Attach(Window w)
    {
        _hotkeys = new HotkeyManager(w);
        RegisterHotkeys();
        _ = Restart();
    }

    private EngineOptions Options() => new()
    {
        InputDeviceId = _s.InputDeviceId,
        OutputDeviceId = _s.OutputDeviceId,
        MonitorDeviceId = _s.MonitorEnabled ? _s.MonitorDeviceId ?? DefaultRenderId() : null,
        ModelsDir = App.ModelsDir,
        Backend = _s.Backend == InferenceBackend.Auto ? InferenceBackend.Cpu : _s.Backend,
        Threads = _s.Threads,
        Streaming = StreamingConfig.ForProfile(_s.Profile, _s.CustomBlockMs),
        F0 = _s.F0,
        // Sem cabo virtual e sem saída escolhida, a saída padrão seriam os alto-falantes: o microfone
        // recapturaria a voz convertida (microfonia). Fica mudo até o usuário escolher uma saída.
        MuteOutput = OutputMutedForSafety,
    };

    public bool OutputMutedForSafety => _s.OutputDeviceId == null && NoVirtualCable;

    private static string? DefaultRenderId() => AudioDevices.List(false).FirstOrDefault(d => d.IsDefault && !d.IsVirtualCable)?.Id;

    private async Task Restart()
    {
        // Pedidos que chegam durante um reinício não são descartados: reexecuta com as opções mais novas.
        if (_restarting) { _restartPending = true; return; }
        _restarting = true;
        try
        {
          do
          {
            _restartPending = false;
            await Task.Run(() => _engine.Start(Options()));
            ApplyEffects();
            var voice = Voices.FirstOrDefault(v => v.Entry.Key == _s.VoiceKey) ?? Voices.FirstOrDefault();
            if (voice != null) await SelectVoice(voice);
            else Status = "nenhuma voz instalada — importe um modelo";
            if (OutputMutedForSafety) Status = "saída muda: instale um cabo virtual ou escolha uma saída em Configurações";
            Raise(nameof(OutputMutedForSafety));
          } while (_restartPending && !_disposed);
        }
        catch (Exception e) { Status = $"erro ao iniciar áudio: {e.Message}"; }
        finally { _restarting = false; }
    }

    // ---------- vozes ----------
    private void LoadVoices()
    {
        Voices.Clear();
        int i = 0;
        foreach (var e in _lib.Entries()) Voices.Add(new VoiceCardVm(e, i++) { IsSelected = e.Key == _s.VoiceKey });
        Raise(nameof(VoiceCount));
    }

    public int VoiceCount => Voices.Count;
    private string _search = "";
    public string Search { get => _search; set { if (Set(ref _search, value)) VoicesView.Refresh(); } }

    private string _currentVoice = "—";
    public string CurrentVoice { get => _currentVoice; private set => Set(ref _currentVoice, value); }

    private async Task SelectVoice(VoiceCardVm v)
    {
        foreach (var c in Voices) c.IsSelected = ReferenceEquals(c, v);
        CurrentVoice = v.Name;
        _s.VoiceKey = v.Entry.Key; Save();
        try { await _engine.SelectVoiceAsync(v.Entry); ApplyEffects(); }
        catch (Exception e) { Status = $"falha ao carregar voz: {e.Message}"; }
    }

    private void ImportVoice()
    {
        var dlg = new OpenFileDialog { Title = "Importar modelo de voz (ONNX exportado pelo Voxium)", Filter = "Modelo ONNX (*.onnx)|*.onnx" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            // valida as entradas do grafo antes de copiar (rejeita modelos incompatíveis) e lê a taxa declarada (40k/48k)
            (int SampleRate, int Hop) fmt;
            using (var syn = new RvcSynthesizer(new OrtSessionFactory(InferenceBackend.Cpu, 1), dlg.FileName)) fmt = (syn.SampleRate, syn.Hop);
            // export_models.py grava voice.json ao lado do model.onnx: aproveita nome, licença e origem
            VoiceInfo? side = null;
            var sideJson = Path.Combine(Path.GetDirectoryName(dlg.FileName) ?? "", "voice.json");
            try { if (File.Exists(sideJson)) side = JsonSerializer.Deserialize<VoiceInfo>(File.ReadAllText(sideJson), VoiceLibrary.Json); }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { /* opcional: usa o nome do arquivo */ }
            var name = !string.IsNullOrWhiteSpace(side?.Name) ? side!.Name.Trim() : Path.GetFileNameWithoutExtension(dlg.FileName);
            _lib.Import(dlg.FileName, name, new VoiceInfo
            {
                Tags = ["Importada"], Streaming = true, SampleRate = fmt.SampleRate, Hop = fmt.Hop,
                License = side?.License, Source = side?.Source,
            });
            LoadVoices();
            Status = $"voz importada: {name}";
        }
        catch (Exception e) { MessageBox.Show(e.Message, "Modelo não importado", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ---------- conversão ----------
    public bool ConversionEnabled
    {
        get => _s.ConversionEnabled;
        set
        {
            if (_s.ConversionEnabled == value) return;
            _s.ConversionEnabled = value; Raise(); Save();
            if (_engine.Pipeline is { } p)
            {
                p.ConversionEnabled = value;
                // o som de confirmação é só para o usuário: nunca vai para o microfone virtual
                if (_s.PlayToggleSounds && _s.MonitorEnabled) p.PlaySound(SoundLoader.ToggleCue(value), monitorOnly: true);
            }
        }
    }

    // ---------- efeitos ----------
    public double Pitch { get => _s.Effects.PitchSemitones; set { _s.Effects.PitchSemitones = Math.Round(value); Raise(); ApplyEffects(); } }
    public double InputGain { get => _s.Effects.InputGainDb; set { _s.Effects.InputGainDb = value; Raise(); ApplyEffects(); } }
    public double OutputGain { get => _s.Effects.OutputGainDb; set { _s.Effects.OutputGainDb = value; Raise(); ApplyEffects(); } }
    public double Bass { get => _s.Effects.BassDb; set { _s.Effects.BassDb = value; Raise(); ApplyEffects(); } }
    public double Treble { get => _s.Effects.TrebleDb; set { _s.Effects.TrebleDb = value; Raise(); ApplyEffects(); } }
    public double Reverb { get => _s.Effects.ReverbWet * 100; set { _s.Effects.ReverbWet = value / 100; Raise(); ApplyEffects(); } }
    public bool NoiseGate { get => _s.Effects.NoiseGate; set { _s.Effects.NoiseGate = value; Raise(); ApplyEffects(); } }
    public double GateThreshold { get => _s.Effects.GateThresholdDb; set { _s.Effects.GateThresholdDb = value; Raise(); ApplyEffects(); } }
    public double MonitorVolume { get => _s.Effects.MonitorVolume * 100; set { _s.Effects.MonitorVolume = value / 100; Raise(); ApplyEffects(); } }
    public double SoundboardVolume { get => _s.Effects.SoundboardVolume * 100; set { _s.Effects.SoundboardVolume = value / 100; Raise(); ApplyEffects(); } }

    private void ApplyEffects()
    {
        if (_engine.Pipeline is not { } p) return;
        var e = _s.Effects;
        p.Effects = new EffectSettings
        {
            InputGainDb = e.InputGainDb, OutputGainDb = e.OutputGainDb, PitchSemitones = e.PitchSemitones,
            BassDb = e.BassDb, TrebleDb = e.TrebleDb, ReverbWet = e.ReverbWet, NoiseGate = e.NoiseGate,
            GateThresholdDb = e.GateThresholdDb, MonitorVolume = e.MonitorVolume, SoundboardVolume = e.SoundboardVolume,
        };
        p.MonitorEnabled = _s.MonitorEnabled;
        p.ConversionEnabled = _s.ConversionEnabled;
        SaveDebounced();
    }

    // ---------- dispositivos e desempenho ----------
    private void LoadDevices()
    {
        void Fill(ObservableCollection<AudioDeviceInfo> c, IEnumerable<AudioDeviceInfo> src) { c.Clear(); foreach (var d in src) c.Add(d); }
        try
        {
            var ins = AudioDevices.List(true); var outs = AudioDevices.List(false);
            Fill(InputDevices, ins); Fill(OutputDevices, outs); Fill(MonitorDevices, outs.Where(d => !d.IsVirtualCable));
            if (_s.OutputDeviceId == null && outs.FirstOrDefault(d => d.IsVirtualCable) is { } cable) _s.OutputDeviceId = cable.Id;
        }
        catch (Exception e) { Status = $"falha ao listar dispositivos: {e.Message}"; }
        Raise(nameof(InputDevice)); Raise(nameof(OutputDevice)); Raise(nameof(MonitorDevice)); Raise(nameof(NoVirtualCable));
    }

    public bool NoVirtualCable => !OutputDevices.Any(d => d.IsVirtualCable);

    public AudioDeviceInfo? InputDevice
    {
        get => InputDevices.FirstOrDefault(d => d.Id == _s.InputDeviceId) ?? InputDevices.FirstOrDefault(d => d.IsDefault);
        set { if (value == null || value.Id == _s.InputDeviceId) return; _s.InputDeviceId = value.Id; Save(); Raise(); _ = Restart(); }
    }
    public AudioDeviceInfo? OutputDevice
    {
        get => OutputDevices.FirstOrDefault(d => d.Id == _s.OutputDeviceId) ?? OutputDevices.FirstOrDefault(d => d.IsDefault);
        set { if (value == null || value.Id == _s.OutputDeviceId) return; _s.OutputDeviceId = value.Id; Save(); Raise(); _ = Restart(); }
    }
    public AudioDeviceInfo? MonitorDevice
    {
        get => MonitorDevices.FirstOrDefault(d => d.Id == _s.MonitorDeviceId) ?? MonitorDevices.FirstOrDefault(d => d.IsDefault) ?? MonitorDevices.FirstOrDefault();
        set { if (value == null || value.Id == _s.MonitorDeviceId) return; _s.MonitorDeviceId = value.Id; Save(); Raise(); if (_s.MonitorEnabled) _ = Restart(); }
    }
    public bool MonitorEnabled
    {
        get => _s.MonitorEnabled;
        set { if (_s.MonitorEnabled == value) return; _s.MonitorEnabled = value; Save(); Raise(); _ = Restart(); }
    }
    public bool PlayToggleSounds { get => _s.PlayToggleSounds; set { _s.PlayToggleSounds = value; Save(); Raise(); } }

    public Choice<LatencyProfile> Profile
    {
        get => Profiles.First(p => p.Value == _s.Profile);
        set { if (value.Value == _s.Profile) return; _s.Profile = value.Value; Save(); Raise(); _ = Restart(); }
    }
    public Choice<F0Method> F0
    {
        get => F0Methods.First(p => p.Value == _s.F0);
        set
        {
            if (value.Value == _s.F0) return;
            _s.F0 = value.Value; Save(); Raise();
            if (_engine.Pipeline is { } p) p.F0 = value.Value; // aplicado pela thread de áudio no próximo bloco
        }
    }
    public Choice<InferenceBackend> Backend
    {
        get => Backends.First(p => p.Value == _s.Backend);
        set { if (value.Value == _s.Backend) return; _s.Backend = value.Value; Save(); Raise(); _ = Restart(); }
    }
    public double Threads { get => _s.Threads; set { int t = (int)Math.Round(value); if (t == _s.Threads) return; _s.Threads = t; Save(); Raise(); } }
    public int MaxThreads => Environment.ProcessorCount;

    private bool _calibrating;
    public bool Calibrating { get => _calibrating; private set => Set(ref _calibrating, value); }
    private string _calibration = "";
    public string CalibrationResult { get => _calibration; private set => Set(ref _calibration, value); }

    /// <summary>Mede o tempo real de inferência em cada backend disponível e escolhe o mais rápido.</summary>
    private async Task Calibrate()
    {
        var voice = Voices.FirstOrDefault(v => v.IsSelected)?.Entry.Model ?? Voices.FirstOrDefault()?.Entry.Model;
        if (voice == null) return;
        Calibrating = true; CalibrationResult = "medindo…";
        var cfg = StreamingConfig.ForProfile(_s.Profile, _s.CustomBlockMs);
        var results = new List<(InferenceBackend b, double ms)>();
        var backends = new List<InferenceBackend> { InferenceBackend.Cpu };
        if (OrtSessionFactory.DirectMLAvailable()) backends.Add(InferenceBackend.DirectML);
        foreach (var b in backends)
        {
            try
            {
                double ms = await Task.Run(() =>
                {
                    using var shared = new SharedModels(new OrtSessionFactory(b, _s.Threads), App.ModelsDir);
                    using var conv = RvcStreamingConverter.Create(shared, voice, cfg);
                    var x = new float[conv.InputBlockSamples]; var y = new float[conv.OutputBlockSamples];
                    for (int i = 0; i < x.Length; i++) x[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 150 * i / 16000.0));
                    var t = new List<double>();
                    for (int k = 0; k < 6; k++) { conv.Process(x, y); if (k > 0) t.Add(conv.LastTimings.TotalMs); }
                    t.Sort(); return t[t.Count / 2];
                });
                results.Add((b, ms));
            }
            catch (Exception e) { results.Add((b, double.NaN)); Debug.WriteLine(e); }
        }
        var best = results.Where(r => !double.IsNaN(r.ms)).OrderBy(r => r.ms).FirstOrDefault();
        CalibrationResult = string.Join("  ·  ", results.Select(r => $"{(r.b == InferenceBackend.Cpu ? "CPU" : "GPU")}: {(double.IsNaN(r.ms) ? "falhou" : $"{r.ms:F0} ms/bloco")}")) +
                            (best.ms > 0 ? $"  →  {(best.b == InferenceBackend.Cpu ? "CPU" : "GPU")} ({best.ms / cfg.BlockMs:P0} do tempo real)" : "");
        Calibrating = false;
        if (best.ms > 0 && _s.Backend != best.b) { _s.Backend = best.b; Save(); Raise(nameof(Backend)); await Restart(); }
    }

    // ---------- soundboard ----------
    private void AddSound()
    {
        var dlg = new OpenFileDialog { Title = "Adicionar som", Filter = "Áudio (*.wav;*.mp3;*.aiff;*.wma;*.m4a)|*.wav;*.mp3;*.aiff;*.wma;*.m4a", Multiselect = true };
        if (dlg.ShowDialog() != true) return;
        foreach (var f in dlg.FileNames)
        {
            // primeiro Ctrl+Alt+1..9 livre (evita duplicar após remoções)
            var free = Enumerable.Range(1, 9).Select(i => $"Ctrl+Alt+{i}").FirstOrDefault(h => _s.Soundboard.All(x => x.Hotkey != h));
            var it = new SoundboardItem { Name = Path.GetFileNameWithoutExtension(f), Path = f, Hotkey = free };
            _s.Soundboard.Add(it); Sounds.Add(new SoundVm(it));
        }
        Save(); RegisterHotkeys();
    }

    private void PlaySound(SoundboardItem it)
    {
        if (_engine.Pipeline is not { } p) return;
        try
        {
            if (!_soundCache.TryGetValue(it.Path, out var data)) _soundCache[it.Path] = data = SoundLoader.Load48kMono(it.Path);
            p.PlaySound(data);
        }
        catch (Exception e) { Status = $"não foi possível tocar {it.Name}: {e.Message}"; }
    }

    // ---------- gravação ----------
    public string RecordingsFolder => _s.RecordingsFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Voxium");
    private bool _recording;
    public bool IsRecording { get => _recording; private set => Set(ref _recording, value); }
    private string _lastRecording = "";
    public string LastRecording { get => _lastRecording; private set => Set(ref _lastRecording, value); }
    private string? _recPath;

    private void ToggleRecording()
    {
        if (_engine.Pipeline is not { } p) return;
        if (!IsRecording)
        {
            _recPath = Path.Combine(RecordingsFolder, $"voxium-{DateTime.Now:yyyyMMdd-HHmmss}.wav");
            p.StartRecording(_recPath); IsRecording = true;
        }
        else
        {
            var d = p.StopRecording(); IsRecording = false;
            LastRecording = $"{Path.GetFileName(_recPath)} ({d.TotalSeconds:F1} s)";
        }
    }

    // ---------- atalhos ----------
    public string? HotkeyToggle { get => _s.Hotkeys.ToggleConversion; set { _s.Hotkeys.ToggleConversion = value; Save(); Raise(); RegisterHotkeys(); } }
    public string? HotkeyStopSounds { get => _s.Hotkeys.StopSounds; set { _s.Hotkeys.StopSounds = value; Save(); Raise(); RegisterHotkeys(); } }
    public string? HotkeyPushToTalk { get => _s.Hotkeys.PushToTalk; set { _s.Hotkeys.PushToTalk = value; Save(); Raise(); } }
    private string _hotkeyInfo = "";
    public string HotkeyInfo { get => _hotkeyInfo; private set => Set(ref _hotkeyInfo, value); }

    private void RegisterHotkeys()
    {
        if (_hotkeys == null) return;
        _hotkeys.Clear();
        var failed = new List<string>();
        void Reg(string? g, Action a) { if (!string.IsNullOrWhiteSpace(g) && !_hotkeys.Register(g, a)) failed.Add(g!); }
        Reg(_s.Hotkeys.ToggleConversion, () => ConversionEnabled = !ConversionEnabled);
        Reg(_s.Hotkeys.StopSounds, () => _engine.Pipeline?.StopSounds());
        foreach (var it in _s.Soundboard) Reg(it.Hotkey, () => PlaySound(it));
        HotkeyInfo = failed.Count == 0 ? "" : $"Atalhos indisponíveis (inválidos ou em uso por outro programa): {string.Join(", ", failed)}";
    }

    // ---------- métricas (10 Hz) ----------
    private double _inLevel = -60, _outLevel = -60;
    public double InputLevel { get => _inLevel; private set => Set(ref _inLevel, value); }
    public double OutputLevel { get => _outLevel; private set => Set(ref _outLevel, value); }
    private string _latency = "—";
    public string LatencyText { get => _latency; private set => Set(ref _latency, value); }
    private string _load = "—";
    public string LoadText { get => _load; private set => Set(ref _load, value); }
    private string _status = "iniciando…";
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string BackendName => _engine.BackendName;
    private bool _talking = true;
    public bool Talking { get => _talking; private set => Set(ref _talking, value); }

    private void Tick()
    {
        if (_engine.Pipeline is not { } p) return;
        var m = p.Metrics;
        InputLevel = Math.Max(-60, m.InputLevelDb);
        OutputLevel = Math.Max(-60, m.OutputLevelDb);
        LatencyText = m.Converting ? $"{_engine.EstimatedLatencyMs(m):F0} ms" : "bypass";
        LoadText = m.Converting ? $"{m.Rtf:P0} do tempo real" : "—";
        Raise(nameof(BackendName));
        // push-to-talk: só transmite com a tecla pressionada
        bool ptt = !string.IsNullOrWhiteSpace(_s.Hotkeys.PushToTalk);
        Talking = !ptt || HotkeyManager.IsHeld(_s.Hotkeys.PushToTalk);
        p.TalkGate = Talking;
    }

    // ---------- persistência ----------
    private DispatcherTimer? _saveTimer;
    private void Save()
    {
        try { SettingsStore.Save(_s); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = $"não foi possível salvar as configurações: {e.Message}"; }
    }
    private bool _disposed;
    private void SaveDebounced()
    {
        _saveTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => { _saveTimer!.Stop(); Save(); }, Application.Current!.Dispatcher);
        _saveTimer.Stop(); _saveTimer.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _saveTimer?.Stop();
        if (IsRecording) _engine.Pipeline?.StopRecording();
        Save();
        _hotkeys?.Dispose();
        _engine.Dispose();
    }
}
