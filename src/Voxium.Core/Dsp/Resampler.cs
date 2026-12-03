namespace Voxium.Core.Dsp;

/// <summary>
/// Resampler polifásico de razão racional L/M com sinc janelado (Kaiser), com estado para streaming.
/// A saída tem atraso fixo de <see cref="DelayInputSamples"/> amostras de entrada (lookahead do filtro).
/// </summary>
public sealed class Resampler
{
    public int InputRate { get; }
    public int OutputRate { get; }
    private readonly int _l, _m, _k; // up, down, meia-largura do filtro (em amostras de entrada)
    private readonly float[] _table; // [_l][2K]
    private float[] _buf;
    private int _count;          // amostras válidas em _buf
    private long _bufStartAbs;   // índice absoluto da amostra _buf[0]
    private long _outIndex;      // próxima amostra de saída (absoluta)

    public Resampler(int inputRate, int outputRate, int halfTaps = 24, double cutoff = 0.94, double kaiserBeta = 8.0)
    {
        InputRate = inputRate; OutputRate = outputRate;
        int g = Gcd(inputRate, outputRate);
        _l = outputRate / g; _m = inputRate / g;
        double ratio = Math.Min(1.0, (double)_l / _m);
        double fc = cutoff * ratio;
        _k = (int)Math.Ceiling(halfTaps / ratio);
        int taps = 2 * _k;
        _table = new float[_l * taps];
        double i0Beta = BesselI0(kaiserBeta);
        for (int p = 0; p < _l; p++)
        {
            double frac = (double)p / _l;
            double sum = 0;
            for (int j = 0; j < taps; j++)
            {
                double x = (j - _k + 1) - frac; // distância da amostra ao instante de saída
                double sinc = Math.Abs(x) < 1e-12 ? 1.0 : Math.Sin(Math.PI * fc * x) / (Math.PI * fc * x);
                double r = x / _k;
                double w = Math.Abs(r) >= 1 ? 0 : BesselI0(kaiserBeta * Math.Sqrt(1 - r * r)) / i0Beta;
                double v = fc * sinc * w;
                _table[p * taps + j] = (float)v;
                sum += v;
            }
            for (int j = 0; j < taps; j++) _table[p * taps + j] = (float)(_table[p * taps + j] / sum); // ganho DC = 1
        }
        _buf = new float[Math.Max(4096, 4 * taps)];
        Reset();
    }

    public int DelayInputSamples => _k;
    public bool IsIdentity => _l == _m;

    public void Reset()
    {
        Array.Clear(_buf);
        _count = _k - 1; // histórico de zeros
        _bufStartAbs = -(_k - 1);
        _outIndex = 0;
    }

    /// <summary>Número máximo de saídas que <paramref name="inputCount"/> entradas podem gerar.</summary>
    public int MaxOutput(int inputCount) => (int)((long)(inputCount + 1) * _l / _m) + 2;

    /// <summary>Processa entrada e escreve saída; retorna o número de amostras escritas.</summary>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        if (IsIdentity)
        {
            input.CopyTo(output);
            return input.Length;
        }
        EnsureCapacity(_count + input.Length);
        input.CopyTo(_buf.AsSpan(_count));
        _count += input.Length;
        int taps = 2 * _k;
        int written = 0;
        long availEndAbs = _bufStartAbs + _count; // exclusivo
        while (written < output.Length)
        {
            long num = _outIndex * _m;
            long i = num / _l;
            int phase = (int)(num % _l);
            if (i + _k >= availEndAbs) break; // precisa de x[i+K]
            int baseIdx = (int)(i - _k + 1 - _bufStartAbs);
            var h = _table.AsSpan(phase * taps, taps);
            var x = _buf.AsSpan(baseIdx, taps);
            float acc = 0;
            for (int j = 0; j < taps; j++) acc += h[j] * x[j];
            output[written++] = acc;
            _outIndex++;
        }
        // descarta o que não será mais necessário
        long nextI = _outIndex * _m / _l;
        int drop = (int)(nextI - _k + 1 - _bufStartAbs);
        if (drop > 0)
        {
            drop = Math.Min(drop, _count);
            _buf.AsSpan(drop, _count - drop).CopyTo(_buf);
            _count -= drop;
            _bufStartAbs += drop;
        }
        return written;
    }

    /// <summary>Reamostragem de um sinal completo, sem atraso, com comprimento round(n·L/M).</summary>
    public static float[] ResampleAll(ReadOnlySpan<float> input, int inputRate, int outputRate, int halfTaps = 24)
    {
        if (inputRate == outputRate) return input.ToArray();
        var r = new Resampler(inputRate, outputRate, halfTaps);
        int outLen = (int)Math.Round((double)input.Length * outputRate / inputRate);
        // descarta a parte correspondente ao atraso: alimenta K amostras de lookahead e compensa depois
        var padded = new float[input.Length + 2 * r._k + 2];
        input.CopyTo(padded);
        var tmp = new float[r.MaxOutput(padded.Length)];
        int n = r.Process(padded, tmp);
        // Saída absoluta j corresponde ao instante de entrada j·M/L (o atraso é apenas de disponibilidade).
        var result = new float[outLen];
        Array.Copy(tmp, result, Math.Min(outLen, n));
        return result;
    }

    private void EnsureCapacity(int need)
    {
        if (need <= _buf.Length) return;
        int cap = _buf.Length;
        while (cap < need) cap *= 2;
        Array.Resize(ref _buf, cap);
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }

    private static double BesselI0(double x)
    {
        double sum = 1, term = 1, q = x * x / 4;
        for (int k = 1; k < 50; k++) { term *= q / (k * k); sum += term; if (term < 1e-12 * sum) break; }
        return sum;
    }
}
