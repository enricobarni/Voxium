using Microsoft.ML.OnnxRuntime;
using Voxium.Core.Dsp;

namespace Voxium.Inference;

/// <summary>Extrator de conteúdo linguístico ContentVec (HuBERT, camada final, 768-D, 50 frames/s a 16 kHz).</summary>
public sealed class ContentVecExtractor : IDisposable
{
    public const int Dim = 768;
    private readonly InferenceSession _s;

    public ContentVecExtractor(OrtSessionFactory f, string path) { _s = f.Create(path); }

    public static int FrameCount(int samples) => samples < 400 ? 0 : (samples - 400) / 320 + 1;

    /// <summary>Retorna features [frames, 768] (row-major).</summary>
    public float[] Extract(ReadOnlySpan<float> audio16k, out int frames)
    {
        var input = audio16k.ToArray();
        using var x = OrtValue.CreateTensorValueFromMemory(input, [1, input.Length]);
        using var ro = new RunOptions();
        using var res = _s.Run(ro, ["audio"], [x], ["feats"]);
        var shape = res[0].GetTensorTypeAndShape().Shape;
        frames = (int)shape[1];
        return res[0].GetTensorDataAsSpan<float>().ToArray();
    }

    public void Dispose() => _s.Dispose();
}

/// <summary>Extrator de F0 RMVPE (mel 128 → saliência 360 bins de 20 cents), 100 frames/s a 16 kHz.</summary>
public sealed class RmvpeF0 : IDisposable
{
    private readonly InferenceSession _s;
    private readonly MelSpectrogram _mel = new();
    public float Threshold { get; set; } = 0.03f;

    public RmvpeF0(OrtSessionFactory f, string path) { _s = f.Create(path); }

    /// <summary>F0 em Hz por frame (1 + n/160 frames; 0 = não vozeado).</summary>
    public float[] Compute(ReadOnlySpan<float> audio16k)
    {
        int frames = _mel.FrameCount(audio16k.Length);
        int padded = 32 * ((frames - 1) / 32 + 1);
        var mel = new float[128 * padded]; // padding constante 0, como a referência
        _mel.Compute(audio16k, mel, padded);
        using var x = OrtValue.CreateTensorValueFromMemory(mel, [1, 128, padded]);
        using var ro = new RunOptions();
        using var res = _s.Run(ro, ["input"], [x], ["output"]);
        var sal = res[0].GetTensorDataAsSpan<float>();
        var f0 = new float[frames];
        PitchUtils.DecodeRmvpe(sal, frames, f0, Threshold);
        return f0;
    }

    public void Dispose() => _s.Dispose();
}

/// <summary>Sintetizador RVC v2 (TextEncoder + flow + NSF-HiFiGAN) exportado por tools/model-prep.</summary>
public sealed class RvcSynthesizer : IDisposable
{
    private readonly InferenceSession _s;
    private readonly Random _rng;
    public int SampleRate { get; }
    public int Hop { get; }
    public int SpeakerCount { get; }

    public static readonly string[] RequiredInputs =
        ["phone", "phone_lengths", "pitch", "pitchf", "sid", "rnd", "skip_head", "return_length"];

    public RvcSynthesizer(OrtSessionFactory f, string path, int sampleRate = 40000, int hop = 400, int seed = 1234)
    {
        _s = f.Create(path);
        var names = _s.InputMetadata.Keys.ToHashSet();
        var missing = RequiredInputs.Where(n => !names.Contains(n)).ToArray();
        if (missing.Length > 0)
        {
            _s.Dispose();
            throw new InvalidDataException($"modelo incompatível com o Voxium (entradas ausentes: {string.Join(", ", missing)}). " +
                                           "Converta-o com tools/model-prep/export_models.py --convert.");
        }
        try { DeclaredFormat = ParseDeclaredFormat(_s.ModelMetadata.CustomMetadataMap); }
        catch { _s.Dispose(); throw; }
        // o formato gravado no grafo pelo exportador prevalece sobre o voice.json (que pode estar errado ou ausente)
        (SampleRate, Hop) = DeclaredFormat ?? (sampleRate, hop);
        HasPhaseInput = names.Contains(PhaseInput);
        _rng = new Random(seed); _seed = (ulong)seed;
    }

    public const int NoiseChannels = 192;
    public const string PhaseInput = "phase0";
    /// <summary>O modelo aceita a fase inicial da fonte harmônica (exportações a partir desta versão); antigas, não.</summary>
    public bool HasPhaseInput { get; }
    private readonly ulong _seed;

    /// <summary>192 normais N(0,1) determinísticas para o frame absoluto <paramref name="frame"/> (SplitMix64 + Box-Muller),
    /// gravadas na coluna <paramref name="t"/> de um tensor [192, frames].</summary>
    public static void FrameNoise(ulong seed, long frame, float[] dst, int t, int frames)
    {
        ulong s = seed * 0x9E3779B97F4A7C15UL ^ (ulong)frame * 0xD1B54A32D192ED03UL;
        for (int c = 0; c < NoiseChannels; c += 2)
        {
            double u1 = 1.0 - (Next(ref s) >> 11) * (1.0 / (1UL << 53)), u2 = (Next(ref s) >> 11) * (1.0 / (1UL << 53));
            double r = Math.Sqrt(-2 * Math.Log(u1));
            dst[c * frames + t] = (float)(r * Math.Cos(2 * Math.PI * u2));
            dst[(c + 1) * frames + t] = (float)(r * Math.Sin(2 * Math.PI * u2));
        }
        static ulong Next(ref ulong x)
        {
            ulong z = x += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL; z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>Taxa e hop gravados no .onnx por export_models.py; null em exportações antigas (assumidas 40 kHz).</summary>
    public (int SampleRate, int Hop)? DeclaredFormat { get; }

    public static (int SampleRate, int Hop)? ParseDeclaredFormat(IReadOnlyDictionary<string, string> meta)
    {
        bool hasSr = meta.TryGetValue("voxium.sample_rate", out var s), hasHop = meta.TryGetValue("voxium.hop", out var h);
        if (!hasSr && !hasHop) return null;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (!int.TryParse(s, System.Globalization.NumberStyles.None, inv, out int sr) ||
            !int.TryParse(h, System.Globalization.NumberStyles.None, inv, out int hop) || hop <= 0 || sr != hop * 100 || sr is < 16000 or > 48000)
            throw new InvalidDataException($"formato de áudio declarado no modelo é inválido (taxa '{s}', hop '{h}'): esperado frames de 10 ms até 48 kHz.");
        return (sr, hop);
    }

    /// <summary>Sintetiza os frames [skipHead, skipHead+returnLength) usando todo o contexto.</summary>
    /// <param name="noiseStartFrame">Índice absoluto (no fluxo) do primeiro frame da janela. Quando informado, o ruído do
    /// prior é função do instante absoluto: janelas sobrepostas usam o mesmo ruído no mesmo instante e as partes que o
    /// SOLA mistura ficam coerentes. Sem ele, ruído novo a cada chamada.</param>
    /// <param name="phase0">Fase da fundamental (ciclos, 0..1) no início do frame <paramref name="skipHead"/>; ignorada por
    /// modelos sem a entrada <c>phase0</c>.</param>
    public float[] Synthesize(float[] feats, int frames, long[] pitch, float[] pitchf, int speakerId, int skipHead, int returnLength,
                              long? noiseStartFrame = null, float phase0 = 0)
    {
        if (feats.Length != frames * ContentVecExtractor.Dim) throw new ArgumentException("feats com tamanho incorreto");
        if (skipHead < 0 || skipHead + returnLength > frames) throw new ArgumentOutOfRangeException(nameof(returnLength));
        var rnd = new float[NoiseChannels * frames];
        if (noiseStartFrame is long n0)
            for (int t = 0; t < frames; t++) FrameNoise(_seed, n0 + t, rnd, t, frames);
        else
            for (int i = 0; i < rnd.Length; i += 2)
            {   // Box-Muller
                double u1 = 1.0 - _rng.NextDouble(), u2 = _rng.NextDouble();
                double r = Math.Sqrt(-2 * Math.Log(u1));
                rnd[i] = (float)(r * Math.Cos(2 * Math.PI * u2));
                if (i + 1 < rnd.Length) rnd[i + 1] = (float)(r * Math.Sin(2 * Math.PI * u2));
            }
        using var vPhone = OrtValue.CreateTensorValueFromMemory(feats, [1, frames, ContentVecExtractor.Dim]);
        using var vLen = OrtValue.CreateTensorValueFromMemory(new long[] { frames }, [1]);
        using var vPitch = OrtValue.CreateTensorValueFromMemory(pitch, [1, frames]);
        using var vPitchf = OrtValue.CreateTensorValueFromMemory(pitchf, [1, frames]);
        using var vSid = OrtValue.CreateTensorValueFromMemory(new long[] { speakerId }, [1]);
        using var vRnd = OrtValue.CreateTensorValueFromMemory(rnd, [1, NoiseChannels, frames]);
        using var vSkip = OrtValue.CreateTensorValueFromMemory(new long[] { skipHead }, [1]);
        using var vRet = OrtValue.CreateTensorValueFromMemory(new long[] { returnLength }, [1]);
        using var vPhase = OrtValue.CreateTensorValueFromMemory(new float[] { phase0 }, [1]);
        using var ro = new RunOptions();
        using var res = HasPhaseInput
            ? _s.Run(ro, [.. RequiredInputs, PhaseInput], [vPhone, vLen, vPitch, vPitchf, vSid, vRnd, vSkip, vRet, vPhase], ["audio"])
            : _s.Run(ro, RequiredInputs, [vPhone, vLen, vPitch, vPitchf, vSid, vRnd, vSkip, vRet], ["audio"]);
        return res[0].GetTensorDataAsSpan<float>().ToArray();
    }

    public void Dispose() => _s.Dispose();
}
