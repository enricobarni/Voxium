using System.Diagnostics;
using Voxium.Core.Conversion;
using Voxium.Core.Dsp;
using Voxium.Core.Settings;
using Voxium.Core.Voices;

namespace Voxium.Inference;

/// <summary>Modelos compartilhados (ContentVec + RMVPE) — carregados uma vez, reutilizados entre vozes.</summary>
public sealed class SharedModels : IDisposable
{
    public OrtSessionFactory Factory { get; }
    public ContentVecExtractor ContentVec { get; }
    public RmvpeF0 Rmvpe { get; }
    public string ModelsDir { get; }

    public SharedModels(OrtSessionFactory factory, string modelsDir)
    {
        Factory = factory; ModelsDir = modelsDir;
        ContentVec = new ContentVecExtractor(factory, Path.Combine(modelsDir, "contentvec.onnx"));
        try { Rmvpe = new RmvpeF0(factory, Path.Combine(modelsDir, "rmvpe.onnx")); }
        catch { ContentVec.Dispose(); throw; }
    }

    public void Dispose() { ContentVec.Dispose(); Rmvpe.Dispose(); }
}

/// <summary>
/// Conversão RVC em streaming. Janela a 16 kHz = [contexto | crossfade | busca | bloco].
/// O encoder vê toda a janela; o decoder gera só [crossfade+busca+bloco]; SOLA costura os blocos na taxa de saída.
/// </summary>
public sealed class RvcStreamingConverter : IVoiceConverter
{
    public const int Sr = 16000;
    public const int FrameSamples = 160; // 10 ms
    private readonly SharedModels _shared;
    private readonly RvcSynthesizer _synth;
    private readonly Yin _yin = new();
    private readonly float[] _window;
    private readonly int _ctx, _xf, _search, _block; // amostras a 16 kHz
    private readonly int _outRate;
    private readonly Sola _sola;
    private readonly bool _ownsSynth;

    public StreamingConfig Config { get; }
    public int InputBlockSamples => _block;
    public int OutputBlockSamples { get; }
    public ConversionParams Params { get; set; } = new();
    public ConversionTimings LastTimings { get; private set; } = new(0, 0, 0, 0);
    public string BackendName => _shared.Factory.Name;
    public VoiceInfo? Voice { get; }

    public RvcStreamingConverter(SharedModels shared, RvcSynthesizer synth, StreamingConfig cfg, VoiceInfo? voice = null, bool ownsSynth = true)
    {
        _shared = shared; _synth = synth; Config = cfg; Voice = voice; _ownsSynth = ownsSynth;
        static int Frames(int ms) => Math.Max(1, (int)Math.Round(ms / 10.0)) * FrameSamples;
        _ctx = Frames(cfg.ContextMs); _xf = Frames(cfg.CrossfadeMs); _search = cfg.SearchMs <= 0 ? 0 : Frames(cfg.SearchMs);
        _block = Frames(cfg.BlockMs);
        _window = new float[_ctx + _xf + _search + _block];
        _outRate = cfg.OutputSampleRate;
        int Out(int n16) => (int)((long)n16 * _outRate / Sr);
        OutputBlockSamples = Out(_block);
        _sola = new Sola(OutputBlockSamples, Out(_xf), Out(_search));
    }

    public static RvcStreamingConverter Create(SharedModels shared, VoiceInfo voice, StreamingConfig cfg)
    {
        var synth = new RvcSynthesizer(shared.Factory, voice.ModelPath, voice.SampleRate, voice.Hop);
        return new RvcStreamingConverter(shared, synth, cfg, voice);
    }

    public void Reset() { Array.Clear(_window); _sola.Reset(); }

    private void Shift(ReadOnlySpan<float> block)
    {
        if (block.Length != _block) throw new ArgumentException($"bloco deve ter {_block} amostras a 16 kHz");
        Array.Copy(_window, _block, _window, 0, _window.Length - _block);
        block.CopyTo(_window.AsSpan(_window.Length - _block));
    }

    public void PushSilence(ReadOnlySpan<float> block16k, Span<float> output)
    {
        Shift(block16k);
        output.Slice(0, OutputBlockSamples).Clear();
        _sola.Reset(); // próximo bloco com voz entra com fade-in
    }

    public void Process(ReadOnlySpan<float> block16k, Span<float> output)
    {
        Shift(block16k);
        var p = Params;
        var sw = Stopwatch.StartNew();
        int frames = _window.Length / FrameSamples;

        // 1) conteúdo linguístico: 50 fps → 100 fps (vizinho mais próximo, como F.interpolate ×2 do RVC)
        var cv = _shared.ContentVec.Extract(_window, out int f50);
        var feats = new float[frames * ContentVecExtractor.Dim];
        for (int t = 0; t < frames; t++)
        {
            int src = Math.Min(t / 2, f50 - 1);
            Array.Copy(cv, src * ContentVecExtractor.Dim, feats, t * ContentVecExtractor.Dim, ContentVecExtractor.Dim);
        }
        double tContent = sw.Elapsed.TotalMilliseconds;

        // 2) frequência fundamental
        float[] f0;
        if (p.F0Method == F0Method.Yin)
        {
            f0 = new float[frames + 1];
            _yin.Compute(_window, f0);
        }
        else f0 = _shared.Rmvpe.Compute(_window);
        var pitchf = new float[frames];
        Array.Copy(f0, pitchf, Math.Min(frames, f0.Length));
        PitchUtils.Transpose(pitchf, p.PitchSemitones);
        var pitch = new long[frames];
        for (int t = 0; t < frames; t++) pitch[t] = PitchUtils.Coarse(pitchf[t]);
        double tF0 = sw.Elapsed.TotalMilliseconds - tContent;

        // 3) síntese apenas da parte nova (+ margens de crossfade/busca)
        int skip = _ctx / FrameSamples;
        int ret = frames - skip;
        var wav = _synth.Synthesize(feats, frames, pitch, pitchf, p.SpeakerId, skip, ret);
        double tSynth = sw.Elapsed.TotalMilliseconds - tContent - tF0;

        // 4) reamostragem para a taxa de saída e SOLA
        var outWav = Resampler.ResampleAll(wav, _synth.SampleRate, _outRate);
        if (outWav.Length < _sola.InputLength)
            Array.Resize(ref outWav, _sola.InputLength);
        _sola.Process(outWav, output);
        LastTimings = new ConversionTimings(tContent, tF0, tSynth, sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>Converte um arquivo inteiro pelo mesmo caminho de streaming (útil para testes e CLI).
    /// Retorna saída alinhada à entrada (compensa a latência algorítmica).</summary>
    public float[] ConvertAll(ReadOnlySpan<float> audio16k)
    {
        Reset();
        int lagOut = (int)((long)(_xf + _search) * _outRate / Sr);
        int totalBlocks = (audio16k.Length + _xf + _search) / _block + 2;
        var outAll = new float[totalBlocks * OutputBlockSamples];
        var block = new float[_block];
        for (int b = 0; b < totalBlocks; b++)
        {
            Array.Clear(block);
            int start = b * _block;
            if (start < audio16k.Length) audio16k.Slice(start, Math.Min(_block, audio16k.Length - start)).CopyTo(block);
            Process(block, outAll.AsSpan(b * OutputBlockSamples, OutputBlockSamples));
        }
        int want = (int)((long)audio16k.Length * _outRate / Sr);
        var res = new float[want];
        Array.Copy(outAll, Math.Min(lagOut, outAll.Length), res, 0, Math.Min(want, outAll.Length - lagOut));
        return res;
    }

    public void Dispose() { if (_ownsSynth) _synth.Dispose(); }
}
