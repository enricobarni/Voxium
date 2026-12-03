namespace Voxium.Core.Conversion;

/// <summary>Parâmetros de streaming. Todos os tempos em ms são arredondados para múltiplos de 10 ms (1 frame).</summary>
public sealed record StreamingConfig
{
    public int BlockMs { get; init; } = 300;
    public int ContextMs { get; init; } = 500;   // "extra": contexto passado visto pelo encoder
    public int CrossfadeMs { get; init; } = 50;
    public int SearchMs { get; init; } = 10;
    /// <summary>Futuro visto pelo modelo e não emitido: os últimos frames de cada janela (sem contexto à direita, onde
    /// ContentVec/RMVPE erram mais) são recalculados no bloco seguinte. Soma o mesmo valor à latência.</summary>
    public int LookaheadMs { get; init; }
    public int OutputSampleRate { get; init; } = 48000;

    public static StreamingConfig ForProfile(Settings.LatencyProfile p, int? customBlockMs = null) => p switch
    {
        // lookahead: medido com fala humana e voz 48 kHz (TEST_REPORT §7): UTMOS 3,61 -> 3,76 com 120 ms no Equilibrado
        Settings.LatencyProfile.LowLatency => new() { BlockMs = customBlockMs ?? 200, ContextMs = 400, CrossfadeMs = 40, LookaheadMs = 40 },
        Settings.LatencyProfile.Quality => new() { BlockMs = customBlockMs ?? 500, ContextMs = 800, CrossfadeMs = 80, LookaheadMs = 120 },
        _ => new() { BlockMs = customBlockMs ?? 300, ContextMs = 500, CrossfadeMs = 50, LookaheadMs = 120 },
    };

    /// <summary>Latência algorítmica (sem buffers de dispositivo nem tempo de inferência).</summary>
    public int AlgorithmicLatencyMs => BlockMs + CrossfadeMs + SearchMs + LookaheadMs;
}

public sealed record ConversionParams
{
    public int SpeakerId { get; init; }
    public double PitchSemitones { get; init; }
    public Settings.F0Method F0Method { get; init; } = Settings.F0Method.Rmvpe;
}

public sealed record ConversionTimings(double ContentMs, double F0Ms, double SynthMs, double TotalMs);

/// <summary>Conversor de voz em streaming: recebe blocos a 16 kHz, devolve blocos na taxa de saída.</summary>
public interface IVoiceConverter : IDisposable
{
    StreamingConfig Config { get; }
    int InputBlockSamples { get; }
    int OutputBlockSamples { get; }
    ConversionParams Params { get; set; }
    ConversionTimings LastTimings { get; }
    string BackendName { get; }

    /// <summary>Converte um bloco (exatamente <see cref="InputBlockSamples"/> amostras a 16 kHz).</summary>
    void Process(ReadOnlySpan<float> block16k, Span<float> output);

    /// <summary>Registra um bloco silencioso sem rodar a rede (mantém o contexto coerente e economiza CPU).</summary>
    void PushSilence(ReadOnlySpan<float> block16k, Span<float> output);

    void Reset();
}
