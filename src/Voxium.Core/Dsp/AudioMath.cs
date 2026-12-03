namespace Voxium.Core.Dsp;

public static class AudioMath
{
    public static float DbToLinear(double db) => (float)Math.Pow(10, db / 20);
    public static double LinearToDb(double v) => 20 * Math.Log10(Math.Max(v, 1e-9));

    public static float Rms(ReadOnlySpan<float> x)
    {
        if (x.Length == 0) return 0;
        double s = 0;
        foreach (var v in x) s += v * v;
        return (float)Math.Sqrt(s / x.Length);
    }

    public static float Peak(ReadOnlySpan<float> x)
    {
        float p = 0;
        foreach (var v in x) p = Math.Max(p, Math.Abs(v));
        return p;
    }

    /// <summary>Ganho com rampa linear de <paramref name="from"/> a <paramref name="to"/> ao longo do bloco (evita "zipper noise").</summary>
    public static void RampGain(Span<float> x, float from, float to)
    {
        if (from == to) { if (from != 1f) for (int i = 0; i < x.Length; i++) x[i] *= from; return; }
        float step = (to - from) / Math.Max(1, x.Length);
        for (int i = 0; i < x.Length; i++) x[i] *= from + step * i;
    }

    /// <summary>Limitador suave: linear até 0,8; acima, compressão tanh até ±1.</summary>
    public static void SoftClip(Span<float> x)
    {
        const float knee = 0.8f;
        for (int i = 0; i < x.Length; i++)
        {
            float v = x[i], a = Math.Abs(v);
            if (a > knee) x[i] = Math.Sign(v) * (knee + (1 - knee) * MathF.Tanh((a - knee) / (1 - knee)));
        }
    }

    public static void MixInto(Span<float> dst, ReadOnlySpan<float> src, float gain)
    {
        int n = Math.Min(dst.Length, src.Length);
        for (int i = 0; i < n; i++) dst[i] += src[i] * gain;
    }
}
