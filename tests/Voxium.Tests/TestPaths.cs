using System.Text.Json;

namespace Voxium.Tests;

internal static class TestPaths
{
    public static readonly string Root = FindRoot();
    public static string Fixtures => Path.Combine(Root, "tests", "fixtures");
    public static string Models => Path.Combine(Root, "models");
    public static bool ModelsAvailable =>
        File.Exists(Path.Combine(Models, "contentvec.onnx")) &&
        File.Exists(Path.Combine(Models, "rmvpe.onnx")) &&
        File.Exists(Path.Combine(Models, "voices", "voxium-base", "model.onnx"));

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Voxium.slnx"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("raiz do repositório não encontrada");
    }

    public static float[] Bin(string name)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Fixtures, name + ".bin"));
        var f = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, f, 0, bytes.Length);
        return f;
    }

    public static int[] Shape(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "fixtures.json")));
        return doc.RootElement.GetProperty(name).EnumerateArray().Select(e => e.GetInt32()).ToArray();
    }

    public static void RequireModels() => Assert.SkipUnless(ModelsAvailable, "modelos ONNX ausentes (rode tools/model-prep)");
}
