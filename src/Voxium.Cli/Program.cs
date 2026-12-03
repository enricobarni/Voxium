using System.Diagnostics;
using Voxium.Audio;
using Voxium.Core.Audio;
using Voxium.Core.Conversion;
using Voxium.Core.Dsp;
using Voxium.Core.Settings;
using Voxium.Core.Voices;
using EffectSettings = Voxium.Core.Settings.EffectSettings;
using Voxium.Inference;

namespace Voxium.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Length == 0) { Usage(); return 1; }
        var opt = Options.Parse(args.Skip(1).ToArray());
        try
        {
            return args[0] switch
            {
                "bench" => Bench(opt),
                "convert" => Convert(opt),
                "devices" => Devices(),
                "live" => Live(opt),
                "selftest" => SelfTest.Run(ModelsDir(opt), Console.Out),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"erro: {e.Message}");
            return 2;
        }
    }

    private static int Unknown(string c) { Console.Error.WriteLine($"comando desconhecido: {c}"); Usage(); return 1; }

    private static void Usage() => Console.WriteLine("""
        voxium-cli <comando> [opções]
          bench    [--backend cpu|dml] [--threads N] [--profile low|balanced|quality] [--block ms] [--f0 rmvpe|yin] [--seconds s] [--in arquivo.wav]
          devices  lista dispositivos de entrada/saída (marca cabos virtuais)
          live     [--input id | --input-file fala.wav] [--output id] [--monitor id] [--seconds s] [--record arquivo.wav] [--mute] [--pitch st] [--profile ...]
          selftest verifica modelos, inferência e dispositivos
          convert  --in entrada.wav --out saida.wav [--voice id] [--speaker n] [--pitch st] [--backend cpu|dml] [--profile ...] [--f0 ...]
        opções comuns: --models <pasta>  (padrão: ./models ao lado do executável ou na raiz do repositório)
        ajustes de experimento: --context ms --crossfade ms --lookahead ms (convert/bench/live), --noise random (convert), --jitter ms (live)
        """);

    internal static string ModelsDir(Options o)
    {
        if (o.Get("models") is { } m) return m;
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var d = new DirectoryInfo(start);
            while (d != null)
            {
                var c = Path.Combine(d.FullName, "models");
                if (File.Exists(Path.Combine(c, "contentvec.onnx"))) return c;
                d = d.Parent;
            }
        }
        throw new DirectoryNotFoundException("pasta models/ não encontrada (use --models)");
    }

    internal static StreamingConfig Config(Options o, int outRate = 48000)
    {
        var p = (o.Get("profile") ?? "balanced") switch
        {
            "low" => LatencyProfile.LowLatency, "quality" => LatencyProfile.Quality, _ => LatencyProfile.Balanced,
        };
        int? block = o.Get("block") is { } b ? int.Parse(b) : null;
        var cfg = StreamingConfig.ForProfile(p, block) with { OutputSampleRate = outRate };
        // ajustes finos para experimentos de qualidade (nao expostos no app)
        if (o.Get("context") is { } c) cfg = cfg with { ContextMs = int.Parse(c) };
        if (o.Get("crossfade") is { } x) cfg = cfg with { CrossfadeMs = int.Parse(x) };
        if (o.Get("lookahead") is { } la) cfg = cfg with { LookaheadMs = int.Parse(la) };
        return cfg;
    }

    internal static OrtSessionFactory Factory(Options o) => new(
        (o.Get("backend") ?? "cpu") is "dml" or "directml" ? InferenceBackend.DirectML : InferenceBackend.Cpu,
        int.Parse(o.Get("threads") ?? Math.Clamp(Environment.ProcessorCount / 2, 1, 8).ToString()));

    internal static VoiceInfo Voice(string modelsDir, Options o)
    {
        var lib = new VoiceLibrary(Path.Combine(modelsDir, "voices"));
        var all = lib.Scan();
        var id = o.Get("voice") ?? "voxium-base";
        return all.FirstOrDefault(v => v.Id == id) ?? throw new ArgumentException($"voz '{id}' não encontrada ({string.Join(", ", all.Select(v => v.Id))})");
    }

    internal static float[] Input16k(Options o, string modelsDir, int seconds)
    {
        string? path = o.Get("in");
        if (path == null)
        {
            var d = new DirectoryInfo(modelsDir).Parent;
            var cand = d == null ? null : Path.Combine(d.FullName, "tests", "fixtures", "speech16k.wav");
            path = cand != null && File.Exists(cand) ? cand : null;
        }
        float[] x;
        if (path != null)
        {
            var (s, sr) = WavFile.ReadMono(path);
            x = Resampler.ResampleAll(s, sr, 16000);
        }
        else
        {   // sinal sintético vozeado (sem arquivo): dente-de-serra filtrada com vibrato
            x = new float[16000 * seconds]; double ph = 0;
            for (int i = 0; i < x.Length; i++)
            {
                double f = 150 + 20 * Math.Sin(2 * Math.PI * 4 * i / 16000.0);
                ph += f / 16000; ph -= Math.Floor(ph);
                x[i] = (float)(0.3 * (2 * ph - 1));
            }
        }
        if (x.Length < 16000 * seconds)
        {   // repete até a duração pedida
            var y = new float[16000 * seconds];
            for (int i = 0; i < y.Length; i++) y[i] = x[i % x.Length];
            x = y;
        }
        return x;
    }

    private static int Bench(Options o)
    {
        var models = ModelsDir(o);
        int seconds = int.Parse(o.Get("seconds") ?? "10");
        var cfg = Config(o);
        var sw = Stopwatch.StartNew();
        using var shared = new SharedModels(Factory(o), models);
        var voice = Voice(models, o);
        using var conv = RvcStreamingConverter.Create(shared, voice, cfg);
        double loadMs = sw.Elapsed.TotalMilliseconds;
        conv.Params = new ConversionParams
        {
            SpeakerId = voice.SpeakerId,
            F0Method = o.Get("f0") == "yin" ? F0Method.Yin : F0Method.Rmvpe,
        };
        var input = Input16k(o, models, seconds);
        var outBuf = new float[conv.OutputBlockSamples];
        var rows = new List<ConversionTimings>();
        int blocks = input.Length / conv.InputBlockSamples;
        var proc = Process.GetCurrentProcess();
        var cpu0 = proc.TotalProcessorTime; var wall0 = Stopwatch.StartNew();
        for (int b = 0; b < blocks; b++)
        {
            conv.Process(input.AsSpan(b * conv.InputBlockSamples, conv.InputBlockSamples), outBuf);
            if (b > 0) rows.Add(conv.LastTimings);
        }
        double wall = wall0.Elapsed.TotalMilliseconds;
        proc.Refresh();
        double cpuPct = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / wall / Environment.ProcessorCount * 100;
        static double P(List<double> v, double q) { v.Sort(); return v[Math.Min(v.Count - 1, (int)(v.Count * q))]; }
        var tot = rows.Select(r => r.TotalMs).ToList();
        Console.WriteLine($"backend={conv.BackendName} perfil: bloco={cfg.BlockMs}ms contexto={cfg.ContextMs}ms crossfade={cfg.CrossfadeMs}ms f0={conv.Params.F0Method}");
        Console.WriteLine($"carga dos modelos: {loadMs:F0} ms; blocos medidos: {rows.Count}");
        Console.WriteLine($"conteudo  mediana {P(rows.Select(r => r.ContentMs).ToList(), 0.5),7:F1} ms");
        Console.WriteLine($"f0        mediana {P(rows.Select(r => r.F0Ms).ToList(), 0.5),7:F1} ms");
        Console.WriteLine($"sintese   mediana {P(rows.Select(r => r.SynthMs).ToList(), 0.5),7:F1} ms");
        Console.WriteLine($"total     mediana {P(tot, 0.5),7:F1} ms  p95 {P(tot, 0.95):F1} ms  max {tot.Max():F1} ms");
        Console.WriteLine($"RTF (p50) {P(tot, 0.5) / cfg.BlockMs:F3}   CPU media do processo {cpuPct:F0}% de {Environment.ProcessorCount} nucleos logicos");
        Console.WriteLine($"memoria: working set {proc.WorkingSet64 / 1048576} MB, privada {proc.PrivateMemorySize64 / 1048576} MB");
        Console.WriteLine($"latencia algoritmica {cfg.AlgorithmicLatencyMs} ms + inferencia p95 {P(tot, 0.95):F0} ms");
        return P(tot, 0.95) < cfg.BlockMs ? 0 : 3;
    }

    private static int Devices()
    {
        foreach (var cap in new[] { true, false })
        {
            Console.WriteLine(cap ? "Entradas:" : "Saidas:");
            foreach (var d in AudioDevices.List(cap))
                Console.WriteLine($"  {(d.IsDefault ? "*" : " ")} {d.Name} [{d.SampleRate} Hz, {d.Channels} ch]{(d.IsVirtualCable ? " (cabo virtual)" : "")}{Environment.NewLine}      id={d.Id}");
        }
        if (!AudioDevices.List(false).Any(d => d.IsVirtualCable))
            Console.WriteLine("Nenhum cabo virtual encontrado: instale um (p.ex. VB-CABLE) para usar o Voxium como microfone em outros apps.");
        return 0;
    }

    private static int Live(Options o)
    {
        var models = ModelsDir(o);
        int seconds = int.Parse(o.Get("seconds") ?? "10");
        using var eng = new AudioEngine();
        eng.StatusChanged += s => Console.WriteLine($"[status] {s}");
        var cfg = Config(o);
        eng.Start(new EngineOptions
        {
            InputDeviceId = o.Get("input"), OutputDeviceId = o.Get("output"), MonitorDeviceId = o.Get("monitor"),
            ModelsDir = models, Backend = Factory(o).Backend, Threads = Factory(o).Threads, Streaming = cfg,
            F0 = o.Get("f0") == "yin" ? F0Method.Yin : F0Method.Rmvpe, MuteOutput = o.Get("mute") != null,
            InputFile = o.Get("input-file"),
            JitterBufferMs = o.Get("jitter") is { } j ? int.Parse(j) : new EngineOptions().JitterBufferMs,
        });
        var voice = Voice(models, o);
        eng.SelectVoiceAsync(new VoiceEntry(voice, voice.SpeakerId, voice.Name)).GetAwaiter().GetResult();
        eng.Pipeline!.Effects = new EffectSettings
        {
            PitchSemitones = double.Parse(o.Get("pitch") ?? "0", System.Globalization.CultureInfo.InvariantCulture),
            NoiseGate = o.Get("nogate") == null,
        };
        eng.Pipeline.MonitorEnabled = o.Get("monitor") != null;
        if (o.Get("record") is { } rec) eng.Pipeline.StartRecording(rec);
        for (int s = 0; s < seconds; s++)
        {
            Thread.Sleep(1000);
            var m = eng.Pipeline.Metrics;
            Console.WriteLine($"t={s + 1,3}s entrada {m.InputLevelDb,6:F1} dB saida {m.OutputLevelDb,6:F1} dB | blocos {m.Blocks} silenciosos {m.SkippedSilentBlocks} atrasados {m.LateBlocks} | inferencia p95 {m.InferenceP95Ms:F0} ms | fila saida {eng.OutputQueueMs:F0} ms | underruns {eng.OutputUnderruns}");
        }
        var dur = eng.Pipeline.StopRecording();
        var fm = eng.Pipeline.Metrics;
        Console.WriteLine($"latencia estimada ponta a ponta: {eng.EstimatedLatencyMs(fm):F0} ms (algoritmica {fm.AlgorithmicLatencyMs:F0} + inferencia p95 {fm.InferenceP95Ms:F0} + fila de saida {eng.OutputQueueMs:F0} + dispositivos {eng.DeviceLatencyMs:F0})");
        if (dur > TimeSpan.Zero) Console.WriteLine($"gravado: {o.Get("record")} ({dur.TotalSeconds:F1} s)");
        return eng.State == EngineState.Running && fm.Blocks > 0 && eng.Pipeline.LastError == null ? 0 : 4;
    }

    private static int Convert(Options o)
    {
        var models = ModelsDir(o);
        string inPath = o.Get("in") ?? throw new ArgumentException("--in obrigatório");
        string outPath = o.Get("out") ?? throw new ArgumentException("--out obrigatório");
        var (src, sr) = WavFile.ReadMono(inPath);
        var x = Resampler.ResampleAll(src, sr, 16000);
        using var shared = new SharedModels(Factory(o), models);
        var voice = Voice(models, o);
        var cfg = Config(o, 48000);
        using var conv = RvcStreamingConverter.Create(shared, voice, cfg);
        conv.CoherentNoise = o.Get("noise") != "random";
        conv.Params = new ConversionParams
        {
            SpeakerId = o.Get("speaker") is { } s ? int.Parse(s) : voice.SpeakerId,
            PitchSemitones = double.Parse(o.Get("pitch") ?? "0", System.Globalization.CultureInfo.InvariantCulture),
            F0Method = o.Get("f0") == "yin" ? F0Method.Yin : F0Method.Rmvpe,
        };
        var sw = Stopwatch.StartNew();
        var y = conv.ConvertAll(x);
        AudioMath.SoftClip(y);
        WavFile.WritePcm16(outPath, y, cfg.OutputSampleRate);
        Console.WriteLine($"{outPath}: {y.Length / (double)cfg.OutputSampleRate:F2} s em {sw.Elapsed.TotalSeconds:F2} s ({conv.BackendName})");
        return 0;
    }
}

public sealed class Options
{
    private readonly Dictionary<string, string> _v = new(StringComparer.OrdinalIgnoreCase);
    public static Options Parse(string[] a)
    {
        var o = new Options();
        for (int i = 0; i < a.Length; i++)
            if (a[i].StartsWith("--"))
            {
                string k = a[i][2..];
                o._v[k] = i + 1 < a.Length && !a[i + 1].StartsWith("--") ? a[++i] : "true";
            }
        return o;
    }
    public string? Get(string k) => _v.TryGetValue(k, out var v) ? v : null;
}
