using NAudio.Wave;
using Voxium.Core.Dsp;

namespace Voxium.Audio;

/// <summary>Decodifica sons do soundboard (WAV, MP3, AIFF, WMA… via NAudio/Media Foundation) para mono 48 kHz.</summary>
public static class SoundLoader
{
    public static float[] Load48kMono(string path, double maxSeconds = 60)
    {
        using var r = new AudioFileReader(path);
        int ch = r.WaveFormat.Channels, sr = r.WaveFormat.SampleRate;
        long maxFrames = (long)(maxSeconds * sr);
        var mono = new List<float>();
        var buf = new float[sr * ch];
        int n;
        ISampleProvider sp = r;
        while ((n = sp.Read(buf.AsSpan())) > 0 && mono.Count < maxFrames)
            for (int f = 0; f + ch <= n; f += ch)
            {
                float acc = 0;
                for (int c = 0; c < ch; c++) acc += buf[f + c];
                mono.Add(acc / ch);
            }
        return Resampler.ResampleAll(mono.ToArray(), sr, VoicePipeline.OutRate);
    }

    /// <summary>Sons próprios de liga/desliga (sintetizados — nenhum asset de terceiros).</summary>
    public static float[] ToggleCue(bool on)
    {
        int sr = VoicePipeline.OutRate, n = sr * 18 / 100;
        var x = new float[n];
        double f0 = on ? 660 : 880, f1 = on ? 990 : 550, ph = 0;
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / n;
            double f = t < 0.5 ? f0 : f1;
            ph += 2 * Math.PI * f / sr;
            double env = Math.Sin(Math.PI * (t < 0.5 ? t * 2 : (t - 0.5) * 2));
            x[i] = (float)(0.18 * env * Math.Sin(ph));
        }
        return x;
    }
}
