using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Voxium.Audio;

namespace Voxium.App;

public partial class App : Application
{
    /// <summary>Pasta de modelos: ao lado do executável (distribuição) ou na raiz do repositório (desenvolvimento).</summary>
    public static string ModelsDir { get; private set; } = "models";

    /// <summary>Log de diagnóstico em %TEMP%/voxium-app.log (marcos de inicialização e exceções).</summary>
    public static void Log(string msg)
    {
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "voxium-app.log"), $"{DateTime.Now:HH:mm:ss.fff} {msg}{Environment.NewLine}"); } catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        ModelsDir = FindModels();
        Log($"start models={ModelsDir}");
        // A UI é simples; renderizá-la por software evita disputar a GPU com a inferência e contorna
        // drivers que exibem a janela em branco no modo acelerado (observado nesta máquina, Intel UHD).
        // "--gpu-ui" reativa a aceleração por hardware.
        if (!e.Args.Contains("--gpu-ui")) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        Log($"render tier={System.Windows.Media.RenderCapability.Tier >> 16} mode={(e.Args.Contains("--gpu-ui") ? "gpu" : "software")}");
        if (e.Args.Contains("--selftest"))
        {
            // Validação do executável publicado sem abrir janela (usado pelo build e pelos testes de distribuição).
            AttachConsole(-1);
            var log = Path.Combine(Path.GetTempPath(), "voxium-selftest.log");
            using var file = new StreamWriter(log) { AutoFlush = true };
            var both = new TeeWriter(Console.Out, file);
            int code = SelfTest.Run(ModelsDir, both);
            both.WriteLine($"log: {log}");
            Shutdown(code);
            return;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log($"fatal: {ex.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log($"task: {ex.Exception}"); ex.SetObserved(); };
        DispatcherUnhandledException += (_, ex) =>
        {
            Log($"ui: {ex.Exception}");
            MessageBox.Show(ex.Exception.Message, "Voxium — erro inesperado", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        base.OnStartup(e);
        new MainWindow().Show();
    }

    private static string FindModels()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var d = new DirectoryInfo(start);
            while (d != null)
            {
                var c = Path.Combine(d.FullName, "models");
                if (File.Exists(Path.Combine(c, "contentvec.onnx"))) return c;
                d = d.Parent;
            }
        }
        return Path.Combine(AppContext.BaseDirectory, "models");
    }

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

    private sealed class TeeWriter(TextWriter a, TextWriter b) : TextWriter
    {
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
        public override void Write(char value) { a.Write(value); b.Write(value); }
        public override void WriteLine(string? value) { a.WriteLine(value); b.WriteLine(value); }
    }
}
