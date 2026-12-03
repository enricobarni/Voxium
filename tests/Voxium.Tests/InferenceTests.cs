using System.Diagnostics;
using Voxium.Core.Audio;
using Voxium.Core.Conversion;
using Voxium.Core.Dsp;
using Voxium.Core.Settings;
using Voxium.Core.Voices;
using Voxium.Inference;

namespace Voxium.Tests;

/// <summary>Carrega os modelos uma única vez para a classe de testes (≈ 0,8 GB).</summary>
public sealed class ModelFixture : IDisposable
{
    public SharedModels? Shared { get; }
    public VoiceInfo? Voice { get; }
    public float[] Speech { get; }

    public ModelFixture()
    {
        Speech = WavFile.ReadMono(Path.Combine(TestPaths.Fixtures, "speech16k.wav")).Samples;
        if (!TestPaths.ModelsAvailable) return;
        Shared = new SharedModels(new OrtSessionFactory(InferenceBackend.Cpu, 6), TestPaths.Models);
        Voice = new VoiceLibrary(Path.Combine(TestPaths.Models, "voices")).Scan().First(v => v.Id == "voxium-base");
    }

    public void Dispose() => Shared?.Dispose();
}

public class InferenceTests(ModelFixture fx) : IClassFixture<ModelFixture>
{
    private static double Cos(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double d = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++) { d += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return d / Math.Sqrt(na * nb + 1e-12);
    }

    [Fact]
    public void ContentVec_onnx_matches_pytorch_reference()
    {
        TestPaths.RequireModels();
        var feats = fx.Shared!.ContentVec.Extract(fx.Speech, out int frames);
        var refF = TestPaths.Bin("cv_torch");
        var shape = TestPaths.Shape("cv_torch");
        Assert.Equal(shape[0], frames);
        Assert.Equal(ContentVecExtractor.FrameCount(fx.Speech.Length), frames);
        double minCos = 1;
        for (int t = 0; t < frames; t++)
            minCos = Math.Min(minCos, Cos(feats.AsSpan(t * 768, 768), refF.AsSpan(t * 768, 768)));
        Assert.True(minCos > 0.999, $"cosseno mínimo {minCos}");
    }

    [Fact]
    public void Rmvpe_f0_matches_python_reference()
    {
        TestPaths.RequireModels();
        var f0 = fx.Shared!.Rmvpe.Compute(fx.Speech);
        var refF0 = TestPaths.Bin("f0_rmvpe");
        Assert.Equal(refF0.Length, f0.Length);
        int agree = 0, both = 0; var cents = new List<double>();
        for (int i = 0; i < f0.Length; i++)
        {
            if ((f0[i] > 0) == (refF0[i] > 0)) agree++;
            if (f0[i] > 0 && refF0[i] > 0) { both++; cents.Add(Math.Abs(1200 * Math.Log2(f0[i] / refF0[i]))); }
        }
        Assert.True(agree >= 0.98 * f0.Length, $"concordância vozeado/não-vozeado {agree}/{f0.Length}");
        cents.Sort();
        Assert.True(cents[cents.Count / 2] < 1.0, $"erro mediano {cents[cents.Count / 2]} cents");
        Assert.True(cents[(int)(cents.Count * 0.95)] < 10, $"erro p95 {cents[(int)(cents.Count * 0.95)]} cents");
    }

    [Fact]
    public void Synthesizer_respects_skip_head_and_return_length()
    {
        TestPaths.RequireModels();
        using var s = new RvcSynthesizer(fx.Shared!.Factory, fx.Voice!.ModelPath);
        int T = 60; var feats = new float[T * 768]; var rnd = new Random(1);
        for (int i = 0; i < feats.Length; i++) feats[i] = (float)(rnd.NextDouble() - 0.5);
        var pitch = Enumerable.Repeat(60L, T).ToArray();
        var pitchf = Enumerable.Repeat(150f, T).ToArray();
        var full = s.Synthesize(feats, T, pitch, pitchf, 0, 0, T);
        var part = s.Synthesize(feats, T, pitch, pitchf, 0, 40, 20);
        Assert.Equal(T * 400, full.Length);
        Assert.Equal(20 * 400, part.Length);
        Assert.All(full, v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public void Prior_noise_is_a_deterministic_function_of_absolute_frame()
    {
        // mesmo instante absoluto -> mesmo ruído em qualquer janela; instantes diferentes -> ruídos independentes
        var a = new float[RvcSynthesizer.NoiseChannels * 3]; var b = new float[RvcSynthesizer.NoiseChannels * 2];
        for (int t = 0; t < 3; t++) RvcSynthesizer.FrameNoise(1234, 100 + t, a, t, 3);
        for (int t = 0; t < 2; t++) RvcSynthesizer.FrameNoise(1234, 101 + t, b, t, 2);
        for (int c = 0; c < RvcSynthesizer.NoiseChannels; c++)
        {
            Assert.Equal(a[c * 3 + 1], b[c * 2 + 0]);
            Assert.Equal(a[c * 3 + 2], b[c * 2 + 1]);
        }
        var many = new float[RvcSynthesizer.NoiseChannels * 500];
        for (int t = 0; t < 500; t++) RvcSynthesizer.FrameNoise(7, t, many, t, 500);
        double mean = many.Average(v => (double)v), sd = Math.Sqrt(many.Average(v => (v - mean) * (v - mean)));
        Assert.InRange(mean, -0.02, 0.02);
        Assert.InRange(sd, 0.97, 1.03);
        Assert.NotEqual(many[0], many[1]); // frames vizinhos não se repetem
    }

    [Fact]
    public void Current_exports_accept_phase_input()
    {
        TestPaths.RequireModels();
        using var s = new RvcSynthesizer(fx.Shared!.Factory, fx.Voice!.ModelPath);
        Assert.True(s.HasPhaseInput, "voxium-base exportado sem a entrada phase0: reexporte com tools/model-prep/export_models.py");
    }

    [Fact]
    public void Base_voice_declares_40k_and_legacy_exports_default_to_40k()
    {
        TestPaths.RequireModels();
        using var s = new RvcSynthesizer(fx.Shared!.Factory, fx.Voice!.ModelPath);
        Assert.Equal((40000, 400), (s.SampleRate, s.Hop));
        Assert.True(s.DeclaredFormat is null or (40000, 400)); // exportação antiga (sem metadados) ou atual
    }

    [Fact]
    public void Model_48k_uses_declared_format_even_if_voice_json_says_40k()
    {
        TestPaths.RequireModels();
        // modelos 48k de terceiros não são versionados: o teste roda se houver um convertido localmente
        var v48 = new VoiceLibrary(Path.Combine(TestPaths.Models, "voices")).Scan().FirstOrDefault(v => v.SampleRate == 48000);
        Assert.SkipWhen(v48 == null, "nenhuma voz 48 kHz em models/voices (converta com export_models.py --convert)");
        using var s = new RvcSynthesizer(fx.Shared!.Factory, v48!.ModelPath, sampleRate: 40000, hop: 400);
        Assert.Equal((48000, 480), s.DeclaredFormat);
        Assert.Equal(48000, s.SampleRate);
        int T = 40; var feats = new float[T * 768];
        var y = s.Synthesize(feats, T, Enumerable.Repeat(60L, T).ToArray(), Enumerable.Repeat(150f, T).ToArray(), 0, 10, 20);
        Assert.Equal(20 * 480, y.Length);
    }

    [Theory]
    [InlineData("48000", "480", 48000, 480)]
    [InlineData("40000", "400", 40000, 400)]
    public void Parses_declared_format(string sr, string hop, int esr, int ehop) =>
        Assert.Equal((esr, ehop), RvcSynthesizer.ParseDeclaredFormat(new Dictionary<string, string> { ["voxium.sample_rate"] = sr, ["voxium.hop"] = hop }));

    [Theory]
    [InlineData("48000", "400")]   // frame != 10 ms
    [InlineData("48000", null)]    // só um dos campos
    [InlineData("abc", "480")]
    [InlineData("96000", "960")]   // acima de 48 kHz
    public void Rejects_invalid_declared_format(string? sr, string? hop)
    {
        var meta = new Dictionary<string, string>();
        if (sr != null) meta["voxium.sample_rate"] = sr;
        if (hop != null) meta["voxium.hop"] = hop;
        Assert.Throws<InvalidDataException>(() => RvcSynthesizer.ParseDeclaredFormat(meta));
    }

    [Fact]
    public void No_declared_format_returns_null() => Assert.Null(RvcSynthesizer.ParseDeclaredFormat(new Dictionary<string, string>()));

    [Fact]
    public void Rejects_incompatible_onnx_model()
    {
        TestPaths.RequireModels();
        var ex = Assert.Throws<InvalidDataException>(() =>
            new RvcSynthesizer(fx.Shared!.Factory, Path.Combine(TestPaths.Models, "rmvpe.onnx")));
        Assert.Contains("incompatível", ex.Message);
    }

    /// <summary>Encontra o atraso (em frames) que maximiza a concordância de F0 entre duas trilhas.</summary>
    private static (int lag, double medianCents, int frames) AlignF0(float[] a, float[] b, double semitones)
    {
        (int, double, int) best = (0, double.MaxValue, 0);
        for (int lag = -15; lag <= 15; lag++)
        {
            var c = new List<double>();
            for (int i = 0; i < a.Length; i++)
            {
                int j = i + lag;
                if (j < 0 || j >= b.Length || a[i] <= 0 || b[j] <= 0) continue;
                c.Add(Math.Abs(1200 * Math.Log2(b[j] / a[i]) - 100 * semitones));
            }
            if (c.Count < 100) continue;
            c.Sort();
            double med = c[c.Count / 2];
            if (med < best.Item2) best = (lag, med, c.Count);
        }
        return best;
    }

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(5.0, 0)]
    [InlineData(-4.0, 0)]
    [InlineData(5.0, 120)]
    public void Streaming_conversion_preserves_pitch_contour_and_content(double semitones, int lookaheadMs)
    {
        TestPaths.RequireModels();
        var cfg = StreamingConfig.ForProfile(LatencyProfile.Balanced) with { OutputSampleRate = 16000, LookaheadMs = lookaheadMs };
        using var conv = RvcStreamingConverter.Create(fx.Shared!, fx.Voice!, cfg);
        conv.Params = new ConversionParams { SpeakerId = fx.Voice!.SpeakerId, PitchSemitones = semitones };
        var output = conv.ConvertAll(fx.Speech);
        Assert.Equal(fx.Speech.Length, output.Length);
        Assert.All(output, v => Assert.True(float.IsFinite(v)));
        Assert.True(AudioMath.Rms(output) > 0.01, $"saída quase silenciosa: rms {AudioMath.Rms(output)}");

        // F0 da saída acompanha F0 da entrada transposto
        var f0In = fx.Shared!.Rmvpe.Compute(fx.Speech);
        var f0Out = fx.Shared!.Rmvpe.Compute(output);
        var (lag, med, n) = AlignF0(f0In, f0Out, semitones);
        Assert.True(med < 50, $"erro mediano de F0 {med:F1} cents (lag {lag}, {n} frames)");
        Assert.True(Math.Abs(lag) <= 3, $"ConvertAll desalinhado: lag {lag} frames de 10 ms (lookahead {lookaheadMs} ms)");

        // conteúdo: features ContentVec da saída se parecem mais com a entrada alinhada do que desalinhada
        var cIn = fx.Shared!.ContentVec.Extract(fx.Speech, out int fi);
        var cOut = fx.Shared!.ContentVec.Extract(output, out int fo);
        double Mean(int shift)
        {
            double s = 0; int k = 0;
            for (int t = 0; t < Math.Min(fi, fo); t++)
            {
                int u = t + shift; if (u < 0 || u >= fo) continue;
                s += Cos(cIn.AsSpan(t * 768, 768), cOut.AsSpan(u * 768, 768)); k++;
            }
            return s / k;
        }
        int lag50 = (int)Math.Round(lag / 2.0);
        double aligned = Mean(lag50), misaligned = Mean(lag50 + 25); // +0,5 s
        Assert.True(aligned > misaligned + 0.1, $"conteúdo não preservado: alinhado {aligned:F3} vs desalinhado {misaligned:F3}");
    }

    [Fact]
    public void Silence_skips_inference_and_resumes_with_fade_in()
    {
        TestPaths.RequireModels();
        using var conv = RvcStreamingConverter.Create(fx.Shared!, fx.Voice!, StreamingConfig.ForProfile(LatencyProfile.LowLatency));
        var o = new float[conv.OutputBlockSamples];
        var sw = Stopwatch.StartNew();
        conv.PushSilence(new float[conv.InputBlockSamples], o);
        Assert.True(sw.ElapsedMilliseconds < 5);
        Assert.All(o, v => Assert.Equal(0f, v));
        conv.Process(fx.Speech.AsSpan(16000, conv.InputBlockSamples), o);
        Assert.True(Math.Abs(o[0]) < 0.05f, "sem fade-in após silêncio");
    }
}

/// <summary>Testes de desempenho/tempo real: rodam sozinhos (sem outros testes disputando a CPU).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealtimeCollection { public const string Name = "Realtime (isolado)"; }

[Collection(RealtimeCollection.Name)]
public class RealtimePerformanceTests : IDisposable
{
    private readonly ModelFixture fx = new();
    public void Dispose() => fx.Dispose();

    [Fact]
    public void Streaming_block_processing_is_faster_than_realtime_on_cpu()
    {
        TestPaths.RequireModels();
        var cfg = StreamingConfig.ForProfile(LatencyProfile.Balanced);
        using var conv = RvcStreamingConverter.Create(fx.Shared!, fx.Voice!, cfg);
        var outBuf = new float[conv.OutputBlockSamples];
        var times = new List<double>();
        for (int b = 0; b * conv.InputBlockSamples + conv.InputBlockSamples <= fx.Speech.Length; b++)
        {
            var sw = Stopwatch.StartNew();
            conv.Process(fx.Speech.AsSpan(b * conv.InputBlockSamples, conv.InputBlockSamples), outBuf);
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.RemoveAt(0); // aquecimento
        times.Sort();
        double p95 = times[(int)(times.Count * 0.95)];
        TestContext.Current.SendDiagnosticMessage($"bloco {cfg.BlockMs} ms: mediana {times[times.Count / 2]:F0} ms, p95 {p95:F0} ms");
        Assert.True(p95 < cfg.BlockMs, $"p95 {p95:F0} ms ≥ bloco {cfg.BlockMs} ms (não é tempo real)");
    }

}
