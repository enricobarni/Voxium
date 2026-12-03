using Microsoft.ML.OnnxRuntime;
using Voxium.Core.Settings;

namespace Voxium.Inference;

/// <summary>Cria sessões ONNX Runtime para CPU ou DirectML (qualquer GPU DirectX 12: Intel, AMD, NVIDIA).</summary>
public sealed class OrtSessionFactory
{
    public InferenceBackend Backend { get; }
    public int Threads { get; }
    public int DeviceId { get; }

    public OrtSessionFactory(InferenceBackend backend, int threads = 4, int deviceId = 0)
    {
        Backend = backend == InferenceBackend.Auto ? InferenceBackend.Cpu : backend;
        Threads = Math.Max(1, threads);
        DeviceId = deviceId;
    }

    public string Name => Backend == InferenceBackend.DirectML ? $"DirectML (GPU {DeviceId})" : $"CPU ({Threads} threads)";

    public InferenceSession Create(string modelPath)
    {
        if (!File.Exists(modelPath)) throw new FileNotFoundException("modelo ONNX não encontrado", modelPath);
        var o = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Threads,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        // Três sessões rodam em sequência no mesmo bloco; com spin-wait, os pools ociosos competiriam
        // pelos núcleos com a sessão ativa (medido: RTF 1,8 → ver BENCHMARKS.md).
        o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        o.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
        if (Backend == InferenceBackend.DirectML)
        {
            o.EnableMemoryPattern = false; // exigência do provider DirectML
            o.AppendExecutionProvider_DML(DeviceId);
        }
        try { return new InferenceSession(modelPath, o); }
        finally { o.Dispose(); }
    }

    /// <summary>Indica se o provider DirectML está presente no runtime carregado.</summary>
    public static bool DirectMLAvailable()
    {
        try { return OrtEnv.Instance().GetAvailableProviders().Contains("DmlExecutionProvider"); }
        catch { return false; }
    }
}
