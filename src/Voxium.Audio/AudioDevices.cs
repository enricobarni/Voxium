using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Voxium.Audio;

public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault, bool IsVirtualCable, int SampleRate, int Channels);

public static class AudioDevices
{
    // Nomes conhecidos de cabos/microfones virtuais (render que aparece como microfone para outros apps).
    private static readonly string[] VirtualHints =
        ["CABLE Input", "VB-Audio", "VoiceMeeter", "Voicemeeter", "Virtual Audio", "Virtual Cable", "Hi-Fi Cable", "Virtual Speaker"];

    public static bool LooksVirtual(string name) => VirtualHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<AudioDeviceInfo> List(bool capture)
    {
        using var en = new MMDeviceEnumerator();
        var flow = capture ? DataFlow.Capture : DataFlow.Render;
        string? def = null;
        if (en.HasDefaultAudioEndpoint(flow, Role.Communications) || en.HasDefaultAudioEndpoint(flow, Role.Console))
        {
            using var d = en.HasDefaultAudioEndpoint(flow, Role.Console)
                ? en.GetDefaultAudioEndpoint(flow, Role.Console) : en.GetDefaultAudioEndpoint(flow, Role.Communications);
            def = d.ID;
        }
        var res = new List<AudioDeviceInfo>();
        foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            int sr = 0, ch = 0;
            try { using var ac = d.CreateAudioClient(); var mf = ac.MixFormat; sr = mf.SampleRate; ch = mf.Channels; } catch { /* dispositivo ocupado/indisponível */ }
            res.Add(new AudioDeviceInfo(d.ID, d.FriendlyName, d.ID == def, LooksVirtual(d.FriendlyName), sr, ch));
            d.Dispose();
        }
        return res;
    }

    public static MMDevice Open(string? id, bool capture)
    {
        var en = new MMDeviceEnumerator();
        var flow = capture ? DataFlow.Capture : DataFlow.Render;
        if (id != null)
        {
            try
            {
                var d = en.GetDevice(id);
                if (d.State == DeviceState.Active && d.DataFlow == flow) return d;
            }
            catch { /* id antigo/removido: usa o padrão */ }
        }
        return en.GetDefaultAudioEndpoint(flow, Role.Console);
    }

    /// <summary>Converte o buffer capturado (float32 ou PCM16, N canais) para mono float.</summary>
    public static int ToMono(ReadOnlySpan<byte> data, WaveFormat fmt, Span<float> dst)
    {
        int ch = fmt.Channels;
        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                       (fmt is WaveFormatExtensible ext && ext.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
        int bps = fmt.BitsPerSample / 8;
        int frames = data.Length / (bps * ch);
        for (int f = 0; f < frames; f++)
        {
            float acc = 0;
            for (int c = 0; c < ch; c++)
            {
                int o = (f * ch + c) * bps;
                acc += isFloat && bps == 4 ? BitConverter.ToSingle(data.Slice(o, 4))
                     : bps == 2 ? BitConverter.ToInt16(data.Slice(o, 2)) / 32768f
                     : bps == 3 ? ((data[o] | (data[o + 1] << 8) | (data[o + 2] << 16)) << 8 >> 8) / 8388608f
                     : BitConverter.ToInt32(data.Slice(o, 4)) / 2147483648f;
            }
            dst[f] = acc / ch;
        }
        return frames;
    }
}
