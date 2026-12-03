using Voxium.Audio;
using Voxium.Core.Audio;
using Voxium.Core.Conversion;
using Voxium.Core.Dsp;
using Voxium.Core.Settings;
using Voxium.Inference;

namespace Voxium.Tests;

public class PipelineTests(ModelFixture fx) : IClassFixture<ModelFixture>
{
    private static float[] Speech48(ModelFixture fx) => Resampler.ResampleAll(fx.Speech, 16000, 48000);

    private static float[] Drain(RingBuffer r)
    {
        var all = new List<float>(); DrainInto(r, all); return all.ToArray();
    }

    private static void DrainInto(RingBuffer r, List<float> all)
    {
        var b = new float[4800]; int n;
        while ((n = r.Read(b)) > 0) all.AddRange(b.Take(n));
    }

    /// <summary>Alimenta em pedaços de 10 ms e consome a saída como faria o dispositivo de reprodução.</summary>
    private static float[] Run(VoicePipeline p, float[] x, Action<int>? beforeChunk = null)
    {
        var outAll = new List<float>();
        for (int i = 0; i + 480 <= x.Length; i += 480)
        {
            beforeChunk?.Invoke(i);
            p.Feed(x.AsSpan(i, 480));
            DrainInto(p.Output, outAll);
        }
        return outAll.ToArray();
    }

    [Fact]
    public void Bypass_passes_input_through_in_order_with_unity_gain()
    {
        using var p = new VoicePipeline(48000, 300) { ConversionEnabled = false };
        p.Effects = new EffectSettings { NoiseGate = false };
        var x = Speech48(fx);
        var y = Run(p, x);
        Assert.True(y.Length >= x.Length - 14400 * 2, $"saída {y.Length} vs entrada {x.Length}");
        // passagem direta: mesma ordem, atraso apenas do resampler identidade (0) → amostra a amostra
        double maxErr = 0;
        for (int i = 0; i < y.Length; i++) maxErr = Math.Max(maxErr, Math.Abs(y[i] - Math.Clamp(x[i], -0.8f, 0.8f)));
        Assert.True(maxErr < 0.05, $"erro {maxErr}");
    }

    [Fact]
    public void Converts_in_simulated_realtime_and_toggles_without_clicks()
    {
        TestPaths.RequireModels();
        var cfg = StreamingConfig.ForProfile(LatencyProfile.Balanced);
        using var p = new VoicePipeline(48000, cfg.BlockMs);
        var conv = RvcStreamingConverter.Create(fx.Shared!, fx.Voice!, cfg);
        conv.Params = new ConversionParams { SpeakerId = fx.Voice!.SpeakerId };
        p.SetConverter(conv);
        var x = Speech48(fx);
        var rec = Path.Combine(Path.GetTempPath(), $"vx-rec-{Guid.NewGuid():N}.wav");
        p.StartRecording(rec);
        int toggleAt = x.Length / 2 - (x.Length / 2) % 480;
        var y = Run(p, x, i => { if (i == toggleAt) p.ConversionEnabled = false; });
        var dur = p.StopRecording();
        try
        {
            Assert.Null(p.LastError);
            Assert.True(p.Metrics.Blocks >= 30);
            Assert.True(AudioMath.Rms(y.AsSpan(0, y.Length / 2)) > 0.01, "parte convertida silenciosa");
            Assert.All(y, v => Assert.InRange(v, -1f, 1f));
            // sem cliques: maior salto entre amostras consecutivas limitado (a voz a 48 kHz raramente passa de 0,3)
            double maxStep = 0;
            for (int i = 1; i < y.Length; i++) maxStep = Math.Max(maxStep, Math.Abs(y[i] - y[i - 1]));
            Assert.True(maxStep < 0.5, $"salto {maxStep}");
            var (recorded, sr) = WavFile.ReadMono(rec);
            Assert.Equal(48000, sr);
            Assert.Equal(y.Length, recorded.Length);
            Assert.InRange(dur.TotalSeconds, y.Length / 48000.0 - 0.01, y.Length / 48000.0 + 0.01);
        }
        finally { File.Delete(rec); }
    }

    [Fact]
    public void Soundboard_mixes_into_output_and_monitor_only_cue_stays_out()
    {
        using var p = new VoicePipeline(48000, 100) { ConversionEnabled = false, MonitorEnabled = true };
        p.Effects = new EffectSettings { NoiseGate = false, SoundboardVolume = 1, MonitorVolume = 1 };
        var tone = Enumerable.Range(0, 4800).Select(i => (float)(0.3 * Math.Sin(2 * Math.PI * 1000 * i / 48000))).ToArray();
        p.PlaySound(tone);
        p.PlaySound(SoundLoader.ToggleCue(true), monitorOnly: true);
        p.Feed(new float[9600]); // 200 ms de silêncio no microfone (≥ 1 bloco + lookahead do resampler)
        var outY = Drain(p.Output); var monY = Drain(p.Monitor);
        Assert.True(outY.Length >= 4800);
        Assert.InRange(AudioMath.Rms(outY.AsSpan(0, 4800)), 0.18, 0.24);   // tom de 0,3 de pico ≈ 0,212 RMS
        Assert.True(AudioMath.Rms(monY.AsSpan(0, 4800)) > AudioMath.Rms(outY.AsSpan(0, 4800))); // monitor = soundboard + aviso
        p.PlaySound(tone); p.StopSounds();
        p.Feed(new float[9600]);
        Assert.True(AudioMath.Rms(Drain(p.Output)) < 1e-4);
    }

    [Fact]
    public void Effects_apply_gain_and_eq()
    {
        using var p = new VoicePipeline(48000, 100) { ConversionEnabled = false };
        p.Effects = new EffectSettings { NoiseGate = false, OutputGainDb = -6 };
        var x = Enumerable.Range(0, 48000).Select(i => (float)(0.2 * Math.Sin(2 * Math.PI * 1000 * i / 48000))).ToArray();
        var y = Run(p, x);
        double ratio = AudioMath.Rms(y.AsSpan(9600, 19200)) / AudioMath.Rms(x.AsSpan(9600, 19200));
        Assert.InRange(20 * Math.Log10(ratio), -6.3, -5.7);
    }
}

[Trait("Category", "Device")]
[Collection(RealtimeCollection.Name)]
public class DeviceTests
{
    [Fact]
    public void Enumerates_devices_with_formats()
    {
        var caps = AudioDevices.List(capture: true);
        var rens = AudioDevices.List(capture: false);
        Assert.NotEmpty(rens);
        Assert.All(caps.Concat(rens), d => Assert.False(string.IsNullOrEmpty(d.Id)));
        TestContext.Current.SendDiagnosticMessage("captura: " + string.Join(" | ", caps.Select(c => $"{c.Name} {c.SampleRate}Hz/{c.Channels}")));
        TestContext.Current.SendDiagnosticMessage("render: " + string.Join(" | ", rens.Select(c => $"{c.Name} {c.SampleRate}Hz/{c.Channels} virtual={c.IsVirtualCable}")));
    }

    [Fact]
    public async Task Restart_with_new_threads_recreates_inference_sessions()
    {
        Assert.SkipUnless(TestPaths.ModelsAvailable, "modelos ausentes");
        Assert.SkipWhen(AudioDevices.List(capture: true).Count == 0, "sem microfone");
        using var eng = new AudioEngine();
        async Task<string> StartWith(int threads)
        {
            eng.Start(new EngineOptions { ModelsDir = TestPaths.Models, Threads = threads, MuteOutput = true });
            for (int i = 0; i < 200 && eng.State == EngineState.Loading; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Equal(EngineState.Running, eng.State);
            return eng.BackendName;
        }
        var a = await StartWith(2);
        var b = await StartWith(3);
        TestContext.Current.SendDiagnosticMessage($"{a} -> {b}");
        Assert.Contains("(2 threads)", a);
        Assert.Contains("(3 threads)", b); // antes da correção, as sessões antigas (2 threads) eram reutilizadas
    }

    [Fact]
    public async Task Live_engine_captures_converts_and_renders_with_real_devices()
    {
        Assert.SkipUnless(TestPaths.ModelsAvailable, "modelos ausentes");
        Assert.SkipWhen(AudioDevices.List(capture: true).Count == 0, "sem microfone");
        using var eng = new AudioEngine();
        eng.Start(new EngineOptions
        {
            ModelsDir = TestPaths.Models, Threads = 6, MuteOutput = true,
            Streaming = StreamingConfig.ForProfile(LatencyProfile.Balanced),
        });
        var lib = new Voxium.Core.Voices.VoiceLibrary(Path.Combine(TestPaths.Models, "voices"));
        await eng.SelectVoiceAsync(lib.Entries().First());
        eng.Pipeline!.Effects = new EffectSettings { NoiseGate = false }; // força inferência mesmo com sala silenciosa
        await Task.Delay(4000, TestContext.Current.CancellationToken);
        var m = eng.Pipeline!.Metrics;
        TestContext.Current.SendDiagnosticMessage($"blocos={m.Blocks} atrasados={m.LateBlocks} p95={m.InferenceP95Ms:F0}ms underruns={eng.OutputUnderruns} status={eng.Status}");
        Assert.Equal(EngineState.Running, eng.State);
        Assert.Null(eng.Pipeline.LastError);
        Assert.True(m.Blocks >= 8, $"poucos blocos processados: {m.Blocks}");
        Assert.True(m.Converting);
        Assert.True(m.InferenceP95Ms < 300, $"p95 {m.InferenceP95Ms}");
    }
}

public class RingWaveProviderTests
{
    [Fact]
    public void Consumer_drops_excess_beyond_max_queue_at_device_rate()
    {
        // dispositivo a 96 kHz: o limite é calculado na taxa do dispositivo, não em 48 kHz
        var ring = new RingBuffer(96000 * 2);
        var prov = new RingWaveProvider(ring, 96000, 2) { MaxQueuedFrames = 43200 }; // 1,5 × 300 ms a 96 kHz
        ring.Write(Enumerable.Range(0, 60000).Select(i => (float)i).ToArray());
        var buf = new byte[960 * 2 * 4]; // 10 ms estéreo float
        prov.Read(buf);
        Assert.Equal(60000 - 43200 - 960, prov.DroppedFrames);
        Assert.Equal(43200, ring.Count); // ficou exatamente o limite depois de entregar 960 quadros
        // as amostras entregues são as mais novas após o descarte (ordem preservada)
        var first = BitConverter.ToSingle(buf, 0);
        Assert.Equal(60000 - 43200 - 960, first);
    }

    [Fact]
    public void Within_limit_nothing_is_dropped()
    {
        var ring = new RingBuffer(48000);
        var prov = new RingWaveProvider(ring, 48000, 1) { MaxQueuedFrames = 21600 };
        ring.Write(new float[10000]);
        prov.Read(new byte[480 * 4]);
        Assert.Equal(0, prov.DroppedFrames);
        Assert.Equal(10000 - 480, ring.Count);
    }
}
