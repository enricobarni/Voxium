namespace Voxium.Core.Dsp;

/// <summary>
/// Noise gate por envelope RMS com histerese, hold e rampas de ataque/liberação (sem cliques).
/// Também informa se o bloco tem voz, para o motor pular a inferência em silêncio.
/// </summary>
public sealed class NoiseGate
{
    private readonly int _sr;
    private double _env;      // energia média (RMS²) suavizada
    private double _gain;     // ganho atual 0..1
    private int _holdLeft;
    private bool _open;

    public double ThresholdDb { get; set; } = -50;
    public double HysteresisDb { get; set; } = 4;
    public double AttackMs { get; set; } = 2;
    public double ReleaseMs { get; set; } = 80;
    public double HoldMs { get; set; } = 150;
    public bool Enabled { get; set; } = true;
    public bool IsOpen => _open || !Enabled;
    public double EnvelopeDb => 10 * Math.Log10(_env + 1e-12);

    public NoiseGate(int sampleRate) { _sr = sampleRate; }

    public void Reset() { _env = 0; _gain = 0; _holdLeft = 0; _open = false; }

    /// <summary>Aplica o gate no lugar; retorna true se o gate ficou aberto em algum momento do bloco.</summary>
    public bool Process(Span<float> x)
    {
        if (!Enabled) return true;
        double envCoef = Math.Exp(-1.0 / (0.010 * _sr));      // janela ~10 ms
        double att = 1.0 / Math.Max(1, AttackMs * 0.001 * _sr);
        double rel = 1.0 / Math.Max(1, ReleaseMs * 0.001 * _sr);
        double openThr = Math.Pow(10, ThresholdDb / 10);
        double closeThr = Math.Pow(10, (ThresholdDb - HysteresisDb) / 10);
        int holdSamples = (int)(HoldMs * 0.001 * _sr);
        bool anyOpen = false;
        for (int i = 0; i < x.Length; i++)
        {
            double s = x[i];
            _env = envCoef * _env + (1 - envCoef) * s * s;
            if (_env >= openThr) { _open = true; _holdLeft = holdSamples; }
            else if (_env < closeThr)
            {
                if (_holdLeft > 0) _holdLeft--;
                else _open = false;
            }
            _gain = _open ? Math.Min(1, _gain + att) : Math.Max(0, _gain - rel);
            x[i] = (float)(s * _gain);
            anyOpen |= _gain > 0;
        }
        return anyOpen;
    }
}
