namespace Voxium.Core.Dsp;

/// <summary>Utilitários de F0: decodificação RMVPE, transposição e quantização "coarse" usada pelo RVC.</summary>
public static class PitchUtils
{
    public const int RmvpeBins = 360;
    public const double F0Min = 50.0;
    public const double F0Max = 1100.0;
    private static readonly double MelMin = 1127.0 * Math.Log(1.0 + F0Min / 700.0);
    private static readonly double MelMax = 1127.0 * Math.Log(1.0 + F0Max / 700.0);

    public static double BinToCents(int bin) => 20.0 * bin + 1997.3794084376191;

    /// <summary>Média local ponderada (janela de 9 bins em torno do máximo), limiar de saliência. Saída em Hz (0 = não vozeado).</summary>
    public static void DecodeRmvpe(ReadOnlySpan<float> salience, int frames, Span<float> f0, float threshold = 0.03f)
    {
        for (int t = 0; t < frames; t++)
        {
            var row = salience.Slice(t * RmvpeBins, RmvpeBins);
            int center = 0; float max = row[0];
            for (int i = 1; i < RmvpeBins; i++) if (row[i] > max) { max = row[i]; center = i; }
            if (max <= threshold) { f0[t] = 0; continue; }
            double num = 0, den = 0;
            for (int i = center - 4; i <= center + 4; i++)
            {
                if (i < 0 || i >= RmvpeBins) continue; // bins de padding têm saliência 0
                num += row[i] * BinToCents(i);
                den += row[i];
            }
            double cents = num / den;
            f0[t] = (float)(10.0 * Math.Pow(2.0, cents / 1200.0));
        }
    }

    public static void Transpose(Span<float> f0, double semitones)
    {
        if (semitones == 0) return;
        float k = (float)Math.Pow(2.0, semitones / 12.0);
        for (int i = 0; i < f0.Length; i++) f0[i] *= k;
    }

    /// <summary>Quantização em 255 níveis na escala mel (1..255; 1 = não vozeado), idêntica ao pipeline RVC.</summary>
    public static long Coarse(float f0)
    {
        double mel = 1127.0 * Math.Log(1.0 + f0 / 700.0);
        if (mel > 0) mel = (mel - MelMin) * 254.0 / (MelMax - MelMin) + 1.0;
        if (mel <= 1) mel = 1;
        if (mel > 255) mel = 255;
        return (long)Math.Round(mel, MidpointRounding.ToEven);
    }

    public static double HzToCents(double hz) => 1200.0 * Math.Log2(hz / 10.0);
}
