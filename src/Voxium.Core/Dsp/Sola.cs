namespace Voxium.Core.Dsp;

/// <summary>
/// SOLA (Synchronized Overlap-Add): alinha cada novo trecho sintetizado com a cauda do anterior pela
/// correlação cruzada normalizada e faz crossfade Hann. Evita cliques e descontinuidades de fase entre blocos.
/// Entrada por chamada: <c>crossfade + search + block</c> amostras; saída: <c>block</c> amostras.
/// </summary>
public sealed class Sola
{
    public int Block { get; }
    public int Crossfade { get; }
    public int Search { get; }
    private readonly float[] _prevTail;
    private readonly float[] _fadeIn;
    private bool _hasPrev;
    public int LastOffset { get; private set; }

    public Sola(int block, int crossfade, int search)
    {
        Block = block; Crossfade = crossfade; Search = search;
        _prevTail = new float[crossfade];
        _fadeIn = new float[crossfade];
        for (int i = 0; i < crossfade; i++)
        {
            double s = Math.Sin(0.5 * Math.PI * (i + 0.5) / crossfade);
            _fadeIn[i] = (float)(s * s);
        }
    }

    public int InputLength => Crossfade + Search + Block;

    public void Reset() { Array.Clear(_prevTail); _hasPrev = false; }

    public void Process(ReadOnlySpan<float> chunk, Span<float> output)
    {
        if (chunk.Length < InputLength) throw new ArgumentException($"chunk precisa de {InputLength} amostras");
        int offset = 0;
        if (_hasPrev && Search > 0)
        {
            double best = double.NegativeInfinity;
            for (int o = 0; o <= Search; o++)
            {
                double num = 0, den = 1e-8;
                for (int i = 0; i < Crossfade; i++)
                {
                    float c = chunk[o + i];
                    num += c * _prevTail[i];
                    den += c * c;
                }
                double score = num / Math.Sqrt(den);
                if (score > best) { best = score; offset = o; }
            }
        }
        LastOffset = offset;
        var src = chunk.Slice(offset);
        src.Slice(0, Block).CopyTo(output);
        if (_hasPrev)
            for (int i = 0; i < Crossfade && i < Block; i++)
                output[i] = output[i] * _fadeIn[i] + _prevTail[i] * (1 - _fadeIn[i]);
        else
            for (int i = 0; i < Crossfade && i < Block; i++) output[i] *= _fadeIn[i]; // fade-in inicial
        src.Slice(Block, Crossfade).CopyTo(_prevTail);
        _hasPrev = true;
    }

    /// <summary>Encerra suavemente: zera a cauda para o próximo bloco começar com fade-in.</summary>
    public void FadeToSilence() => Reset();
}
