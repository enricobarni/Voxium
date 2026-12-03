namespace Voxium.Core.Dsp;

/// <summary>FFT complexa radix-2 in-place, com tabelas pré-calculadas. Sem alocação por chamada.</summary>
public sealed class Fft
{
    private readonly int _n;
    private readonly int[] _bitrev;
    private readonly float[] _cos;
    private readonly float[] _sin;

    public Fft(int n)
    {
        if (n < 2 || (n & (n - 1)) != 0) throw new ArgumentException("n deve ser potência de 2", nameof(n));
        _n = n;
        int bits = 0;
        while ((1 << bits) < n) bits++;
        _bitrev = new int[n];
        for (int i = 0; i < n; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++) r |= ((i >> b) & 1) << (bits - 1 - b);
            _bitrev[i] = r;
        }
        _cos = new float[n / 2];
        _sin = new float[n / 2];
        for (int i = 0; i < n / 2; i++)
        {
            double a = -2.0 * Math.PI * i / n;
            _cos[i] = (float)Math.Cos(a);
            _sin[i] = (float)Math.Sin(a);
        }
    }

    public int Size => _n;

    /// <summary>Transformada direta (sinal negativo no expoente), sem normalização.</summary>
    public void Forward(Span<float> re, Span<float> im)
    {
        if (re.Length != _n || im.Length != _n) throw new ArgumentException("tamanho incorreto");
        for (int i = 0; i < _n; i++)
        {
            int j = _bitrev[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int size = 2; size <= _n; size <<= 1)
        {
            int half = size >> 1;
            int step = _n / size;
            for (int start = 0; start < _n; start += size)
            {
                for (int k = 0; k < half; k++)
                {
                    float wr = _cos[k * step], wi = _sin[k * step];
                    int a = start + k, b = a + half;
                    float tr = re[b] * wr - im[b] * wi;
                    float ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
            }
        }
    }
}
