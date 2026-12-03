namespace Voxium.Core.Dsp;

/// <summary>Reverb mono no estilo Freeverb (8 combs com amortecimento + 4 all-pass), implementação própria.</summary>
public sealed class Reverb
{
    private static readonly int[] CombTunings = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
    private static readonly int[] AllpassTunings = [556, 441, 341, 225];
    private readonly float[][] _comb;
    private readonly int[] _combIdx;
    private readonly float[] _combStore;
    private readonly float[][] _ap;
    private readonly int[] _apIdx;

    /// <summary>0..1 (mistura úmida).</summary>
    public float Wet { get; set; }
    public float RoomSize { get; set; } = 0.75f;
    public float Damping { get; set; } = 0.4f;

    public Reverb(int sampleRate)
    {
        double k = sampleRate / 44100.0;
        _comb = CombTunings.Select(t => new float[Math.Max(1, (int)(t * k))]).ToArray();
        _combIdx = new int[_comb.Length];
        _combStore = new float[_comb.Length];
        _ap = AllpassTunings.Select(t => new float[Math.Max(1, (int)(t * k))]).ToArray();
        _apIdx = new int[_ap.Length];
    }

    public void Reset()
    {
        foreach (var c in _comb) Array.Clear(c);
        foreach (var a in _ap) Array.Clear(a);
        Array.Clear(_combStore);
    }

    public void Process(Span<float> x)
    {
        if (Wet <= 0.0001f) return;
        float feedback = 0.7f + 0.28f * RoomSize, damp = Damping * 0.4f, inGain = 0.015f;
        float wet = Wet, dry = 1f - 0.5f * Wet;
        for (int i = 0; i < x.Length; i++)
        {
            float input = x[i] * inGain, acc = 0;
            for (int c = 0; c < _comb.Length; c++)
            {
                var buf = _comb[c]; int idx = _combIdx[c];
                float y = buf[idx];
                _combStore[c] = y * (1 - damp) + _combStore[c] * damp;
                buf[idx] = input + _combStore[c] * feedback;
                _combIdx[c] = idx + 1 == buf.Length ? 0 : idx + 1;
                acc += y;
            }
            for (int a = 0; a < _ap.Length; a++)
            {
                var buf = _ap[a]; int idx = _apIdx[a];
                float b = buf[idx];
                buf[idx] = acc + b * 0.5f;
                acc = b - acc;
                _apIdx[a] = idx + 1 == buf.Length ? 0 : idx + 1;
            }
            x[i] = x[i] * dry + acc * wet * 3f;
        }
    }
}
