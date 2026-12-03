using Voxium.Core.Audio;
using Voxium.Core.Dsp;

namespace Voxium.Tests;

public class FftTests
{
    [Fact]
    public void Fft_matches_naive_dft()
    {
        int n = 64; var rnd = new Random(1);
        var re = new float[n]; var im = new float[n];
        for (int i = 0; i < n; i++) re[i] = (float)rnd.NextDouble() - 0.5f;
        var x = (float[])re.Clone();
        new Fft(n).Forward(re, im);
        for (int k = 0; k < n; k++)
        {
            double sr = 0, si = 0;
            for (int t = 0; t < n; t++) { double a = -2 * Math.PI * k * t / n; sr += x[t] * Math.Cos(a); si += x[t] * Math.Sin(a); }
            Assert.Equal(sr, re[k], 3);
            Assert.Equal(si, im[k], 3);
        }
    }

    [Fact]
    public void Fft_rejects_non_power_of_two() => Assert.Throws<ArgumentException>(() => new Fft(100));
}

public class MelTests
{
    [Fact]
    public void Mel_matches_python_reference_on_speech()
    {
        var (audio, sr) = WavFile.ReadMono(Path.Combine(TestPaths.Fixtures, "speech16k.wav"));
        Assert.Equal(16000, sr);
        var expected = TestPaths.Bin("mel_rmvpe");
        var shape = TestPaths.Shape("mel_rmvpe");
        var mel = new MelSpectrogram().Compute(audio, out int frames);
        Assert.Equal(shape[1], frames);
        Assert.Equal(expected.Length, mel.Length);
        double maxErr = 0, sumErr = 0;
        for (int i = 0; i < mel.Length; i++) { double e = Math.Abs(mel[i] - expected[i]); maxErr = Math.Max(maxErr, e); sumErr += e; }
        // log-mel: diferenças vêm de float32 na FFT; exige erro médio < 1e-3 e máximo < 0.05 (em nats)
        Assert.True(sumErr / mel.Length < 1e-3, $"erro médio {sumErr / mel.Length}");
        Assert.True(maxErr < 0.05, $"erro máximo {maxErr}");
    }

    [Fact]
    public void Mel_filterbank_has_slaney_area_normalization()
    {
        var w = MelSpectrogram.MelFilterBank(16000, 1024, 128, 30, 8000);
        // cada filtro triangular com norma slaney integra ~1 (em Hz contínuo): soma·Δf ≈ 1
        double df = 16000.0 / 1024;
        for (int m = 10; m < 128; m += 20)
        {
            double s = 0;
            for (int k = 0; k < 513; k++) s += w[m, k];
            Assert.InRange(s * df, 0.9, 1.1);
        }
    }
}

public class PitchTests
{
    [Fact]
    public void Coarse_matches_rvc_formula_endpoints()
    {
        Assert.Equal(1, PitchUtils.Coarse(0));
        Assert.Equal(1, PitchUtils.Coarse(50));
        Assert.Equal(255, PitchUtils.Coarse(1100));
        Assert.Equal(255, PitchUtils.Coarse(3000));
        var mid = PitchUtils.Coarse(200);
        Assert.InRange(mid, 50, 120);
    }

    [Fact]
    public void Transpose_octave_doubles_frequency()
    {
        var f = new float[] { 100, 0, 220 };
        PitchUtils.Transpose(f, 12);
        Assert.Equal(200, f[0], 3); Assert.Equal(0, f[1]); Assert.Equal(440, f[2], 3);
    }

    [Fact]
    public void Rmvpe_decode_recovers_bin_center_and_respects_threshold()
    {
        var sal = new float[2 * PitchUtils.RmvpeBins];
        sal[100] = 0.9f; sal[99] = 0.3f; sal[101] = 0.3f;  // frame 0: simétrico em torno do bin 100
        sal[PitchUtils.RmvpeBins + 50] = 0.02f;            // frame 1: abaixo do limiar
        var f0 = new float[2];
        PitchUtils.DecodeRmvpe(sal, 2, f0);
        double expected = 10 * Math.Pow(2, PitchUtils.BinToCents(100) / 1200);
        Assert.Equal(expected, f0[0], 1);
        Assert.Equal(0, f0[1]);
    }

    [Theory]
    [InlineData(110.0)]
    [InlineData(220.0)]
    [InlineData(330.0)]
    public void Yin_tracks_harmonic_tone(double hz)
    {
        int sr = 16000; var x = new float[sr];
        for (int i = 0; i < x.Length; i++)
            x[i] = (float)(0.5 * Math.Sin(2 * Math.PI * hz * i / sr) + 0.25 * Math.Sin(4 * Math.PI * hz * i / sr));
        var yin = new Yin(sr);
        var f0 = new float[yin.FrameCount(x.Length)];
        yin.Compute(x, f0);
        var mid = f0.Skip(20).Take(f0.Length - 40).ToArray();
        Assert.All(mid, v => Assert.InRange(v, hz * 0.98, hz * 1.02));
    }
}

public class ResamplerTests
{
    private static (double amp, double freq) Analyze(float[] y, int sr)
    {
        // amplitude por RMS e frequência por cruzamentos de zero no trecho central
        var mid = y.Skip(y.Length / 4).Take(y.Length / 2).ToArray();
        double rms = Math.Sqrt(mid.Average(v => (double)v * v));
        int zc = 0; for (int i = 1; i < mid.Length; i++) if (mid[i - 1] < 0 && mid[i] >= 0) zc++;
        return (rms * Math.Sqrt(2), zc * (double)sr / mid.Length);
    }

    [Theory]
    [InlineData(48000, 16000)]
    [InlineData(16000, 48000)]
    [InlineData(40000, 48000)]
    [InlineData(44100, 16000)]
    [InlineData(40000, 16000)]
    public void Preserves_tone_amplitude_and_frequency(int inSr, int outSr)
    {
        var x = new float[inSr];
        for (int i = 0; i < x.Length; i++) x[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / inSr));
        var y = Resampler.ResampleAll(x, inSr, outSr);
        Assert.Equal(outSr, y.Length);
        var (amp, f) = Analyze(y, outSr);
        Assert.InRange(amp, 0.49, 0.51);
        Assert.InRange(f, 436, 444);
    }

    [Fact]
    public void Matches_librosa_reference_closely()
    {
        var x = new float[48000];
        for (int i = 0; i < x.Length; i++) x[i] = (float)Math.Sin(2 * Math.PI * 440 * i / 48000);
        var y = Resampler.ResampleAll(x, 48000, 16000);
        var r = TestPaths.Bin("resample_sine48_to_16");
        double maxErr = 0;
        for (int i = 1000; i < 15000; i++) maxErr = Math.Max(maxErr, Math.Abs(y[i] - r[i]));
        Assert.True(maxErr < 1e-3, $"erro {maxErr}");
    }

    [Fact]
    public void Attenuates_above_nyquist_when_downsampling()
    {
        var x = new float[48000];
        for (int i = 0; i < x.Length; i++) x[i] = (float)Math.Sin(2 * Math.PI * 12000 * i / 48000); // > 8 kHz
        var y = Resampler.ResampleAll(x, 48000, 16000);
        var rms = Math.Sqrt(y.Skip(2000).Take(12000).Average(v => (double)v * v));
        Assert.True(rms < 0.01, $"aliasing rms {rms}");
    }

    [Fact]
    public void Streaming_in_random_chunks_equals_offline()
    {
        var rnd = new Random(3);
        var x = new float[20000];
        for (int i = 0; i < x.Length; i++) x[i] = (float)(rnd.NextDouble() - 0.5);
        var r1 = new Resampler(48000, 16000);
        var all = new float[r1.MaxOutput(x.Length)];
        int nAll = r1.Process(x, all);
        var r2 = new Resampler(48000, 16000);
        var parts = new List<float>();
        int pos = 0; var tmp = new float[4096];
        while (pos < x.Length)
        {
            int n = Math.Min(rnd.Next(1, 700), x.Length - pos);
            int w = r2.Process(x.AsSpan(pos, n), tmp);
            parts.AddRange(tmp.Take(w)); pos += n;
        }
        Assert.Equal(nAll, parts.Count);
        for (int i = 0; i < nAll; i++) Assert.Equal(all[i], parts[i], 5);
    }
}

public class FilterAndEffectTests
{
    [Fact]
    public void Shelves_have_expected_gain()
    {
        var lo = Biquad.LowShelf(48000, 200, 6);
        Assert.InRange(20 * Math.Log10(lo.Magnitude(48000, 30)), 5.5, 6.5);
        Assert.InRange(20 * Math.Log10(lo.Magnitude(48000, 8000)), -0.3, 0.3);
        var hi = Biquad.HighShelf(48000, 4000, -6);
        Assert.InRange(20 * Math.Log10(hi.Magnitude(48000, 18000)), -6.5, -5.5);
        Assert.InRange(20 * Math.Log10(hi.Magnitude(48000, 100)), -0.3, 0.3);
    }

    [Fact]
    public void Highpass_removes_dc_and_keeps_voice_band()
    {
        var hp = Biquad.HighPass(16000, 80);
        Assert.True(hp.Magnitude(16000, 10) < 0.05);
        Assert.InRange(hp.Magnitude(16000, 1000), 0.98, 1.02);
    }

    [Fact]
    public void Gate_closes_on_silence_and_opens_on_signal()
    {
        var g = new NoiseGate(16000) { ThresholdDb = -40 };
        var quiet = Enumerable.Repeat(0.001f, 8000).ToArray();
        g.Process(quiet);
        Assert.False(g.IsOpen);
        Assert.True(quiet.Skip(4000).All(v => Math.Abs(v) < 1e-4));
        var loud = Enumerable.Range(0, 1600).Select(i => (float)(0.3 * Math.Sin(i * 0.1))).ToArray();
        Assert.True(g.Process(loud));
        Assert.True(g.IsOpen);
    }

    [Fact]
    public void Reverb_adds_tail_and_dry_when_wet_zero()
    {
        var r = new Reverb(48000) { Wet = 0 };
        var x = new float[4800]; x[0] = 1;
        var y = (float[])x.Clone(); r.Process(y);
        Assert.Equal(x, y);
        r.Wet = 0.5f;
        var z = new float[48000]; z[0] = 1; r.Process(z);
        Assert.True(AudioMath.Rms(z.AsSpan(4800, 9600)) > 1e-4, "sem cauda de reverb");
        Assert.True(z.All(v => float.IsFinite(v) && Math.Abs(v) < 2));
    }

    [Fact]
    public void Softclip_bounds_output()
    {
        var x = new float[] { -5, -0.5f, 0, 0.5f, 5 };
        AudioMath.SoftClip(x);
        Assert.All(x, v => Assert.InRange(v, -1f, 1f));
        Assert.Equal(0.5f, x[3]);
    }
}

public class SolaTests
{
    [Fact]
    public void Aligns_phase_shifted_overlapping_chunks_without_discontinuity()
    {
        // Sinal contínuo; cada chunk começa com um deslocamento de fase arbitrário dentro da janela de busca.
        int block = 480, xf = 240, search = 96;
        var sola = new Sola(block, xf, search);
        double f = 220, sr = 48000;
        var outAll = new List<float>();
        var rnd = new Random(5);
        long pos = 0; var outBuf = new float[block];
        for (int c = 0; c < 20; c++)
        {
            int jitter = rnd.Next(0, search);
            var chunk = new float[sola.InputLength];
            for (int i = 0; i < chunk.Length; i++) chunk[i] = (float)Math.Sin(2 * Math.PI * f * (pos - jitter + i) / sr);
            sola.Process(chunk, outBuf);
            outAll.AddRange(outBuf);
            pos += block - 0; // o próximo chunk continua de onde o bloco anterior terminou
            pos += sola.LastOffset - jitter; // compensa: posição real consumida
        }
        // Verifica ausência de saltos: derivada máxima ≈ 2πf/sr (com folga)
        double maxStep = 0;
        for (int i = 1 + block; i < outAll.Count; i++) maxStep = Math.Max(maxStep, Math.Abs(outAll[i] - outAll[i - 1]));
        Assert.True(maxStep < 2 * Math.PI * f / sr * 1.5, $"descontinuidade {maxStep}");
    }

    [Fact]
    public void First_block_fades_in()
    {
        var sola = new Sola(100, 50, 10);
        var chunk = Enumerable.Repeat(1f, sola.InputLength).ToArray();
        var o = new float[100];
        sola.Process(chunk, o);
        Assert.True(o[0] < 0.01f);
        Assert.Equal(1f, o[99]);
    }
}

public class RingBufferTests
{
    [Fact]
    public async Task Concurrent_producer_consumer_preserves_order()
    {
        var rb = new RingBuffer(1024);
        const int total = 200_000;
        var producer = Task.Run(() =>
        {
            var buf = new float[37]; int v = 0;
            while (v < total)
            {
                int n = Math.Min(buf.Length, total - v);
                for (int i = 0; i < n; i++) buf[i] = v + i;
                int w = 0;
                while (w < n) { w += rb.Write(buf.AsSpan(w, n - w)); if (w < n) Thread.Yield(); }
                v += n;
            }
        }, TestContext.Current.CancellationToken);
        var got = new float[53]; int expected = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (expected < total && sw.Elapsed < TimeSpan.FromSeconds(20))
        {
            int n = rb.Read(got);
            for (int i = 0; i < n; i++) Assert.Equal(expected++, (int)got[i]);
            if (n == 0) Thread.Yield();
        }
        await producer;
        Assert.Equal(total, expected);
    }

    [Fact]
    public void Overflow_drops_and_counts()
    {
        var rb = new RingBuffer(8);
        Assert.Equal(8, rb.Write(new float[10]));
        Assert.Equal(1, rb.Overruns);
    }
}

public class WavTests
{
    [Fact]
    public void Roundtrip_pcm16()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voxium-{Guid.NewGuid():N}.wav");
        try
        {
            var x = Enumerable.Range(0, 1000).Select(i => (float)Math.Sin(i * 0.05) * 0.7f).ToArray();
            WavFile.WritePcm16(path, x, 22050);
            var (y, sr) = WavFile.ReadMono(path);
            Assert.Equal(22050, sr);
            Assert.Equal(x.Length, y.Length);
            for (int i = 0; i < x.Length; i++) Assert.Equal(x[i], y[i], 1e-4f); // quantização PCM16 ≤ 1/32767
        }
        finally { File.Delete(path); }
    }
}
