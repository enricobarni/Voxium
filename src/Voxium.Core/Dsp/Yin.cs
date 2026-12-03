namespace Voxium.Core.Dsp;

/// <summary>
/// Estimador de F0 YIN (de Cheveigné &amp; Kawahara, 2002) — modo leve, sem rede neural.
/// Um valor por hop (padrão 160 amostras = 10 ms a 16 kHz), alinhado com o RMVPE (frame t centrado em t·hop).
/// </summary>
public sealed class Yin
{
    private readonly int _sr, _hop, _win, _tauMin, _tauMax;
    private readonly float _threshold;
    private readonly float[] _d;

    public Yin(int sampleRate = 16000, int hop = 160, double fMin = 65, double fMax = 900, float threshold = 0.15f)
    {
        _sr = sampleRate; _hop = hop; _threshold = threshold;
        _tauMin = Math.Max(2, (int)(sampleRate / fMax));
        _tauMax = (int)Math.Ceiling(sampleRate / fMin);
        _win = _tauMax; // janela de integração = maior período
        _d = new float[_tauMax + 1];
    }

    public int FrameCount(int samples) => 1 + samples / _hop;

    public void Compute(ReadOnlySpan<float> audio, Span<float> f0)
    {
        int frames = Math.Min(FrameCount(audio.Length), f0.Length);
        for (int t = 0; t < frames; t++)
        {
            int start = t * _hop - (_win + _tauMax) / 2;
            f0[t] = Frame(audio, start);
        }
    }

    private float Frame(ReadOnlySpan<float> x, int start)
    {
        if (start < 0 || start + _win + _tauMax > x.Length) return 0;
        // energia mínima: evita detectar pitch em silêncio
        double energy = 0;
        for (int i = 0; i < _win; i++) energy += x[start + i] * x[start + i];
        if (energy / _win < 1e-6) return 0;

        _d[0] = 1;
        double running = 0;
        int best = -1;
        for (int tau = 1; tau <= _tauMax; tau++)
        {
            double s = 0;
            for (int i = 0; i < _win; i++)
            {
                double diff = x[start + i] - x[start + i + tau];
                s += diff * diff;
            }
            running += s;
            _d[tau] = running > 0 ? (float)(s * tau / running) : 1f; // diferença normalizada cumulativa
            if (best < 0 && tau >= _tauMin && tau > 2 && _d[tau - 1] < _threshold && _d[tau - 1] <= _d[tau])
                best = tau - 1;
        }
        if (best < 0) return 0;
        // interpolação parabólica
        double b = best;
        if (best > 1 && best < _tauMax)
        {
            double a = _d[best - 1], c = _d[best], e = _d[best + 1];
            double den = a - 2 * c + e;
            if (Math.Abs(den) > 1e-12) b = best + 0.5 * (a - e) / den;
        }
        return (float)(_sr / b);
    }
}
