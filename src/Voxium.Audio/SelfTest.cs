using System.Diagnostics;
using Voxium.Core.Conversion;
using Voxium.Core.Dsp;
using Voxium.Core.Settings;
using Voxium.Core.Voices;
using Voxium.Inference;

namespace Voxium.Audio;

/// <summary>Autoteste usado por <c>voxium-cli selftest</c> e <c>Voxium.exe --selftest</c> (validação do executável publicado).</summary>
public static class SelfTest
{
    public static int Run(string modelsDir, TextWriter log)
    {
        int fails = 0;
        void Check(string name, Func<string> f)
        {
            var sw = Stopwatch.StartNew();
            try { log.WriteLine($"PASS {name}: {f()} ({sw.ElapsedMilliseconds} ms)"); }
            catch (Exception e) { fails++; log.WriteLine($"FAIL {name}: {e.GetType().Name}: {e.Message}"); }
        }

        Check("modelos", () =>
        {
            foreach (var f in new[] { "contentvec.onnx", "rmvpe.onnx" })
                if (!File.Exists(Path.Combine(modelsDir, f))) throw new FileNotFoundException(f);
            return modelsDir;
        });
        var voices = new VoiceLibrary(Path.Combine(modelsDir, "voices")).Scan();
        Check("vozes", () => voices.Count > 0 ? string.Join(", ", voices.Select(v => v.Name)) : throw new Exception("nenhuma voz"));
        Check("directml", () => OrtSessionFactory.DirectMLAvailable() ? "provider disponível" : "indisponível (usa CPU)");
        Check("inferencia", () =>
        {
            using var shared = new SharedModels(new OrtSessionFactory(InferenceBackend.Cpu, 4), modelsDir);
            using var conv = RvcStreamingConverter.Create(shared, voices[0], StreamingConfig.ForProfile(LatencyProfile.Balanced));
            var x = new float[conv.InputBlockSamples];
            double ph = 0;
            for (int i = 0; i < x.Length; i++) { ph += 150.0 / 16000; x[i] = (float)(0.3 * Math.Sin(2 * Math.PI * ph) + 0.1 * Math.Sin(6 * Math.PI * ph)); }
            var y = new float[conv.OutputBlockSamples];
            conv.Process(x, y); conv.Process(x, y);
            if (y.Any(v => !float.IsFinite(v))) throw new Exception("saída não finita");
            double rms = AudioMath.Rms(y);
            if (rms < 1e-4) throw new Exception($"saída silenciosa (rms {rms:E1})");
            return $"bloco {conv.Config.BlockMs} ms em {conv.LastTimings.TotalMs:F0} ms, rms {rms:F3}";
        });
        Check("dispositivos", () =>
        {
            var i = AudioDevices.List(true); var o = AudioDevices.List(false);
            return $"{i.Count} entrada(s), {o.Count} saída(s), cabo virtual: {(o.Any(d => d.IsVirtualCable) ? "sim" : "não")}";
        });
        log.WriteLine(fails == 0 ? "SELFTEST OK" : $"SELFTEST FALHOU ({fails})");
        return fails == 0 ? 0 : 5;
    }
}
