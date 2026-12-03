namespace Voxium.Core.Dsp;

/// <summary>
/// Log-mel compatível com o extrator do RMVPE: STFT centrada (padding reflect), janela Hann periódica,
/// magnitude (não potência), banco mel HTK com normalização "slaney" (área), log(clamp(x, 1e-5)).
/// </summary>
public sealed class MelSpectrogram
{
    public int SampleRate { get; }
    public int NFft { get; }
    public int Hop { get; }
    public int NMels { get; }
    private readonly float[] _window;
    private readonly float[][] _filters; // [mel][bin]
    private readonly int[] _filterStart;
    private readonly int[] _filterEnd;
    private readonly Fft _fft;

    public MelSpectrogram(int sampleRate = 16000, int nFft = 1024, int hop = 160, int nMels = 128, double fMin = 30, double fMax = 8000)
    {
        SampleRate = sampleRate; NFft = nFft; Hop = hop; NMels = nMels;
        _fft = new Fft(nFft);
        _window = new float[nFft];
        for (int i = 0; i < nFft; i++) _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / nFft)); // periódica
        int nBins = nFft / 2 + 1;
        var full = MelFilterBank(sampleRate, nFft, nMels, fMin, fMax);
        _filters = new float[nMels][];
        _filterStart = new int[nMels];
        _filterEnd = new int[nMels];
        for (int m = 0; m < nMels; m++)
        {
            int s = 0, e = nBins;
            while (s < nBins && full[m, s] == 0) s++;
            while (e > s && full[m, e - 1] == 0) e--;
            _filterStart[m] = s; _filterEnd[m] = e;
            _filters[m] = new float[Math.Max(0, e - s)];
            for (int k = s; k < e; k++) _filters[m][k - s] = (float)full[m, k];
        }
    }

    public static double HzToMelHtk(double f) => 2595.0 * Math.Log10(1.0 + f / 700.0);
    public static double MelToHzHtk(double m) => 700.0 * (Math.Pow(10.0, m / 2595.0) - 1.0);

    /// <summary>Banco mel idêntico a librosa.filters.mel(htk=True, norm="slaney").</summary>
    public static double[,] MelFilterBank(int sr, int nFft, int nMels, double fMin, double fMax)
    {
        int nBins = nFft / 2 + 1;
        var fftFreqs = new double[nBins];
        for (int i = 0; i < nBins; i++) fftFreqs[i] = (double)sr / 2 * i / (nBins - 1);
        double mMin = HzToMelHtk(fMin), mMax = HzToMelHtk(fMax);
        var melF = new double[nMels + 2];
        for (int i = 0; i < nMels + 2; i++) melF[i] = MelToHzHtk(mMin + (mMax - mMin) * i / (nMels + 1));
        var w = new double[nMels, nBins];
        for (int m = 0; m < nMels; m++)
        {
            double fd0 = melF[m + 1] - melF[m], fd1 = melF[m + 2] - melF[m + 1];
            double enorm = 2.0 / (melF[m + 2] - melF[m]);
            for (int k = 0; k < nBins; k++)
            {
                double lower = -(melF[m] - fftFreqs[k]) / fd0;
                double upper = (melF[m + 2] - fftFreqs[k]) / fd1;
                w[m, k] = Math.Max(0, Math.Min(lower, upper)) * enorm;
            }
        }
        return w;
    }

    public int FrameCount(int samples) => 1 + samples / Hop;

    /// <summary>Calcula o log-mel em layout [mel, frame] (pronto para tensor [1, nMels, T]).</summary>
    public float[] Compute(ReadOnlySpan<float> audio, out int frames)
    {
        frames = FrameCount(audio.Length);
        var output = new float[NMels * frames];
        Compute(audio, output, frames);
        return output;
    }

    /// <summary>Escreve em <paramref name="output"/> [mel, stride] as primeiras <paramref name="frames"/> colunas.</summary>
    public void Compute(ReadOnlySpan<float> audio, Span<float> output, int stride)
    {
        int frames = FrameCount(audio.Length);
        int pad = NFft / 2;
        int nBins = NFft / 2 + 1;
        Span<float> re = new float[NFft];
        Span<float> im = new float[NFft];
        Span<float> mag = new float[nBins];
        int n = audio.Length;
        for (int t = 0; t < frames; t++)
        {
            int start = t * Hop - pad;
            for (int i = 0; i < NFft; i++)
            {
                int idx = start + i;
                // padding "reflect" (sem repetir a borda), como torch.stft(center=True)
                if (idx < 0) idx = -idx;
                if (idx >= n) idx = 2 * (n - 1) - idx;
                if (idx < 0 || idx >= n) idx = Math.Clamp(idx, 0, n - 1);
                re[i] = audio[idx] * _window[i];
                im[i] = 0;
            }
            _fft.Forward(re, im);
            for (int k = 0; k < nBins; k++) mag[k] = MathF.Sqrt(re[k] * re[k] + im[k] * im[k]);
            for (int m = 0; m < NMels; m++)
            {
                var f = _filters[m];
                int s = _filterStart[m];
                float acc = 0;
                for (int k = 0; k < f.Length; k++) acc += f[k] * mag[s + k];
                output[m * stride + t] = MathF.Log(MathF.Max(acc, 1e-5f));
            }
        }
    }
}
