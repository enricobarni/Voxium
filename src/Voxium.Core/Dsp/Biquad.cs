namespace Voxium.Core.Dsp;

/// <summary>Biquad (Direct Form I transposto) com fórmulas do Audio EQ Cookbook (R. Bristow-Johnson).</summary>
public sealed class Biquad
{
    private double _b0, _b1, _b2, _a1, _a2;
    private double _z1, _z2;

    private Biquad() { _b0 = 1; }

    public static Biquad Identity() => new();

    public static Biquad HighPass(double sr, double f0, double q = 0.7071)
    {
        var b = new Biquad(); b.SetHighPass(sr, f0, q); return b;
    }

    public static Biquad LowShelf(double sr, double f0, double gainDb, double s = 1.0)
    {
        var b = new Biquad(); b.SetLowShelf(sr, f0, gainDb, s); return b;
    }

    public static Biquad HighShelf(double sr, double f0, double gainDb, double s = 1.0)
    {
        var b = new Biquad(); b.SetHighShelf(sr, f0, gainDb, s); return b;
    }

    public void SetHighPass(double sr, double f0, double q)
    {
        double w = 2 * Math.PI * f0 / sr, c = Math.Cos(w), alpha = Math.Sin(w) / (2 * q);
        Set((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + alpha, -2 * c, 1 - alpha);
    }

    public void SetLowShelf(double sr, double f0, double gainDb, double s = 1.0)
    {
        double a = Math.Pow(10, gainDb / 40), w = 2 * Math.PI * f0 / sr, c = Math.Cos(w);
        double alpha = Math.Sin(w) / 2 * Math.Sqrt((a + 1 / a) * (1 / s - 1) + 2), sq = 2 * Math.Sqrt(a) * alpha;
        Set(a * ((a + 1) - (a - 1) * c + sq), 2 * a * ((a - 1) - (a + 1) * c), a * ((a + 1) - (a - 1) * c - sq),
            (a + 1) + (a - 1) * c + sq, -2 * ((a - 1) + (a + 1) * c), (a + 1) + (a - 1) * c - sq);
    }

    public void SetHighShelf(double sr, double f0, double gainDb, double s = 1.0)
    {
        double a = Math.Pow(10, gainDb / 40), w = 2 * Math.PI * f0 / sr, c = Math.Cos(w);
        double alpha = Math.Sin(w) / 2 * Math.Sqrt((a + 1 / a) * (1 / s - 1) + 2), sq = 2 * Math.Sqrt(a) * alpha;
        Set(a * ((a + 1) + (a - 1) * c + sq), -2 * a * ((a - 1) + (a + 1) * c), a * ((a + 1) + (a - 1) * c - sq),
            (a + 1) - (a - 1) * c + sq, 2 * ((a - 1) - (a + 1) * c), (a + 1) - (a - 1) * c - sq);
    }

    private void Set(double b0, double b1, double b2, double a0, double a1, double a2)
    {
        _b0 = b0 / a0; _b1 = b1 / a0; _b2 = b2 / a0; _a1 = a1 / a0; _a2 = a2 / a0;
    }

    public void Reset() { _z1 = _z2 = 0; }

    public void Process(Span<float> x)
    {
        for (int i = 0; i < x.Length; i++)
        {
            double inp = x[i];
            double y = _b0 * inp + _z1;
            _z1 = _b1 * inp - _a1 * y + _z2;
            _z2 = _b2 * inp - _a2 * y;
            x[i] = (float)y;
        }
        if (double.IsNaN(_z1) || double.IsInfinity(_z1)) Reset();
    }

    /// <summary>Magnitude da resposta em frequência (linear) — usada em testes.</summary>
    public double Magnitude(double sr, double f)
    {
        double w = 2 * Math.PI * f / sr;
        var z1 = System.Numerics.Complex.FromPolarCoordinates(1, -w);
        var z2 = z1 * z1;
        var num = _b0 + _b1 * z1 + _b2 * z2;
        var den = 1 + _a1 * z1 + _a2 * z2;
        return (num / den).Magnitude;
    }
}
