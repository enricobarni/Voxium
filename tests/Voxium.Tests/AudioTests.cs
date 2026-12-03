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
        // voz de referência explícita: First() passaria a depender das vozes instaladas (ex.: uma 48 kHz, mais cara)
        await eng.SelectVoiceAsync(lib.Entries().First(v => v.Model.Id == "voxium-base"));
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
    public void Prebuffer_waits_by_time_so_queue_keeps_slack_and_rewaits_after_underrun()
    {
        // um bloco inteiro (300 ms) chega de uma vez: o pré-buffer por contagem tocaria na hora (folga ~0);
        // por tempo, a saída espera 80 ms com dados na fila antes de começar
        var ring = new RingBuffer(48000);
        var prov = new RingWaveProvider(ring, 48000, 1) { PrebufferFrames = 3840 };
        var buf = new byte[480 * 4]; // 10 ms
        ring.Write(Enumerable.Repeat(1f, 14400).ToArray());
        for (int i = 0; i < 7; i++)
        {
            prov.Read(buf);
            Assert.Equal(0f, BitConverter.ToSingle(buf, 0));
            Assert.Equal(14400, ring.Count);
        }
        prov.Read(buf); // 8º: completou 80 ms de espera
        Assert.Equal(1f, BitConverter.ToSingle(buf, 0));
        Assert.Equal(14400 - 480, ring.Count);
        while (ring.Count > 0) prov.Read(buf);
        prov.Read(buf);
        Assert.Equal(1, prov.Underruns);
        ring.Write(Enumerable.Repeat(1f, 14400).ToArray());
        for (int i = 0; i < 7; i++) { prov.Read(buf); Assert.Equal(14400, ring.Count); } // espera de novo
        prov.Read(buf);
        Assert.Equal(14400 - 480, ring.Count);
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

/// <summary>
/// Ponta a ponta pelo microfone virtual: Voxium → "CABLE Input" → (driver) → "CABLE Output" → gravador
/// (o mesmo caminho que Discord/OBS usam). Requer VB-CABLE instalado; senão é ignorado.
/// </summary>
[Collection(RealtimeCollection.Name)]
public class VirtualCableEndToEndTests
{
    [Fact]
    public async Task Converted_voice_arrives_through_virtual_cable_with_pitch_and_bounded_latency()
    {
        Assert.SkipUnless(TestPaths.ModelsAvailable, "modelos ausentes");
        var outs = AudioDevices.List(capture: false);
        var ins = AudioDevices.List(capture: true);
        var cableIn = outs.FirstOrDefault(d => d.Name.StartsWith("CABLE Input", StringComparison.OrdinalIgnoreCase));
        var cableOut = ins.FirstOrDefault(d => d.Name.StartsWith("CABLE Output", StringComparison.OrdinalIgnoreCase));
        Assert.SkipWhen(cableIn == null || cableOut == null, "VB-CABLE não instalado");
        var ct = TestContext.Current.CancellationToken;
        string wav = Path.Combine(TestPaths.Fixtures, "speech16k.wav");

        // "Discord": grava o microfone virtual
        var rec = new List<float>();
        var recLock = new object();
#pragma warning disable CS0618
        using var cap = new NAudio.CoreAudioApi.WasapiCapture(AudioDevices.Open(cableOut!.Id, capture: true), true, 20);
#pragma warning restore CS0618
        int recRate = cap.WaveFormat.SampleRate;
        var tmp = new float[recRate];
        cap.DataAvailable += (_, e) =>
        {
            int n = AudioDevices.ToMono(e.BufferSpan.Slice(0, e.BytesRecorded), cap.WaveFormat, tmp);
            lock (recLock) rec.AddRange(tmp.AsSpan(0, n).ToArray());
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long clock0 = System.Diagnostics.Stopwatch.GetTimestamp();
        cap.StartRecording();
        double tRec = clock.Elapsed.TotalSeconds;

        using var eng = new AudioEngine();
        var lib = new Voxium.Core.Voices.VoiceLibrary(Path.Combine(TestPaths.Models, "voices"));
        eng.Start(new EngineOptions
        {
            ModelsDir = TestPaths.Models, Threads = 6, InputFile = wav, OutputDeviceId = cableIn!.Id,
            Streaming = StreamingConfig.ForProfile(LatencyProfile.Balanced),
        });
        // t0 real da entrada: o primeiro quadro entregue pelo alimentador (não o início de Start, que abre dispositivos)
        while (eng.FeedStartTimestamp == 0) await Task.Delay(1, ct);
        double tFeed = (eng.FeedStartTimestamp - clock0) / (double)System.Diagnostics.Stopwatch.Frequency;
        await eng.SelectVoiceAsync(lib.Entries().First(v => v.Model.Id == "voxium-base")); // não depende das vozes instaladas
        var src48 = SoundLoader.Load48kMono(wav);
        double periodSec = (src48.Length + 48000) / 48000.0;
        // cortes em regime: só durante a 2ª repetição (a 1ª inclui carga da voz e saída do bypass)
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, tFeed - clock.Elapsed.TotalSeconds + periodSec + 1.0)), ct);
        long underrunsWarmup = eng.OutputUnderruns;
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, tFeed - clock.Elapsed.TotalSeconds + 2 * periodSec + 1.5)), ct);
        cap.StopRecording();
        var m = eng.Pipeline!.Metrics;
        double estimated = eng.EstimatedLatencyMs(m), queueMs = eng.OutputQueueMs;
        long underruns = eng.OutputUnderruns - underrunsWarmup;
        eng.Stop();
        float[] y; lock (recLock) y = rec.ToArray();

        // envelopes de energia a 100 quadros/s na linha do tempo do gravador
        int hop = recRate / 100, frames = y.Length / hop;
        var envRec = new double[frames]; var envIn = new double[frames];
        for (int k = 0; k < frames; k++)
        {
            double s = 0; for (int i = 0; i < hop; i++) { double v = y[k * hop + i]; s += v * v; }
            envRec[k] = Math.Sqrt(s / hop);
            double tIn = tRec + k / 100.0 - tFeed;
            if (tIn < 0) continue;
            double tp = tIn % periodSec;
            int idx = (int)(tp * 48000);
            double si = 0; int cnt = 0;
            for (int i = idx; i < Math.Min(idx + 480, src48.Length); i++) { si += src48[i] * src48[i]; cnt++; }
            envIn[k] = cnt > 0 ? Math.Sqrt(si / cnt) : 0;
        }
        // correlação só na 2ª repetição (voz já carregada): procura o atraso de 0 a 1,5 s
        int k0 = (int)((tFeed - tRec + periodSec) * 100), k1 = Math.Min(frames, (int)((tFeed - tRec + 2 * periodSec) * 100));
        int bestLag = 0; double best = double.MinValue;
        for (int lag = 0; lag <= 150; lag++)
        {
            double c = Corr(envRec, envIn, k0, k1, lag);
            if (c > best) { best = c; bestLag = lag; }
        }
        double latencyMs = bestLag * 10;

        // F0 da voz recebida (2ª repetição, alinhada pelo atraso medido) vs. entrada
        int a = (k0 + bestLag) * hop, b = Math.Min(y.Length, (k1 + bestLag) * hop);
        var seg16 = Voxium.Core.Dsp.Resampler.ResampleAll(y.AsSpan(a, b - a).ToArray(), recRate, 16000);
        var (in16, _) = Voxium.Core.Audio.WavFile.ReadMono(wav);
        double f0Out = MedianF0(seg16), f0In = MedianF0(in16);
        double cents = 1200 * Math.Log2(f0Out / f0In);
        double levelDb = 20 * Math.Log10(Math.Sqrt(y.AsSpan(a, b - a).ToArray().Average(v => (double)v * v)) + 1e-12);

        TestContext.Current.SendDiagnosticMessage(
            $"cabo: {cableIn.Name} → {cableOut.Name} | nível {levelDb:F1} dBFS | F0 entrada {f0In:F1} Hz, recebida {f0Out:F1} Hz ({cents:+0;-0} cents) | " +
            $"atraso ponta a ponta medido {latencyMs:F0} ms (correlação {best:F2}), estimado pelo app {estimated:F0} ms (fila {queueMs:F0} ms) | " +
            $"blocos {m.Blocks} atrasados {m.LateBlocks} | cortes aquecimento {underrunsWarmup}, em regime {underruns}");

        Assert.True(levelDb > -40, $"sinal fraco no microfone virtual: {levelDb:F1} dBFS");
        Assert.True(best > 0.5, $"voz recebida não acompanha a entrada (correlação {best:F2})");
        // 1100: o perfil Equilibrado troca ~190 ms de latência por lookahead (voz mais natural) e folga contra
        // jitter (sem cortes); medido 900-930 ms. O controle fino é estimado x medido (abaixo).
        Assert.InRange(latencyMs, 100, 1100);
        Assert.True(Math.Abs(cents) < 100, $"tom recebido difere {cents:F0} cents");
        // porta de ruído ligada (padrão): blocos silenciosos não podem antecipar a saída e esvaziar a fila
        // (antes da correção: ~0,5 corte/s durante a fala; em regime agora deve ser 0, tolerado 1)
        Assert.True(underruns <= 1, $"cortes em regime na saída: {underruns}");
        // a latência exibida ao usuário não pode subestimar a real em mais que ~150 ms (cabo + captura não entram)
        Assert.True(estimated > latencyMs - 150, $"estimativa {estimated:F0} ms subestima a medida {latencyMs:F0} ms");
    }

    private static double Corr(double[] x, double[] r, int k0, int k1, int lag)
    {
        int n = 0; double sx = 0, sr = 0, sxx = 0, srr = 0, sxr = 0;
        for (int k = k0; k < k1 && k + lag < x.Length; k++)
        {
            double u = x[k + lag], v = r[k];
            sx += u; sr += v; sxx += u * u; srr += v * v; sxr += u * v; n++;
        }
        if (n < 10) return double.MinValue;
        double cov = sxr - sx * sr / n, vx = sxx - sx * sx / n, vr = srr - sr * sr / n;
        return vx <= 0 || vr <= 0 ? 0 : cov / Math.Sqrt(vx * vr);
    }

    private static double MedianF0(float[] x16)
    {
        var yin = new Voxium.Core.Dsp.Yin();
        var f0 = new float[yin.FrameCount(x16.Length)];
        yin.Compute(x16, f0);
        var v = f0.Where(f => f > 0).OrderBy(f => f).ToArray();
        return v.Length == 0 ? double.NaN : v[v.Length / 2];
    }
}
