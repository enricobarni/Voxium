using System.Text.Json;
using System.Text.Json.Serialization;

namespace Voxium.Core.Settings;

public enum InferenceBackend { Auto, Cpu, DirectML }
public enum F0Method { Rmvpe, Yin }
public enum LatencyProfile { LowLatency, Balanced, Quality }

public sealed class EffectSettings
{
    public double InputGainDb { get; set; }
    public double OutputGainDb { get; set; }
    public double PitchSemitones { get; set; }
    public double BassDb { get; set; }
    public double TrebleDb { get; set; }
    public double ReverbWet { get; set; }
    public bool NoiseGate { get; set; } = true;
    public double GateThresholdDb { get; set; } = -50;
    public double MonitorVolume { get; set; } = 0.8;
    public double SoundboardVolume { get; set; } = 0.8;
}

public sealed class SoundboardItem
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Hotkey { get; set; }
}

public sealed class HotkeySettings
{
    public string? ToggleConversion { get; set; } = "Ctrl+Alt+V";
    public string? PushToTalk { get; set; }
    public string? StopSounds { get; set; } = "Ctrl+Alt+S";
    public Dictionary<string, string> Voices { get; set; } = new();
}

public sealed class AppSettings
{
    public string? InputDeviceId { get; set; }
    public string? OutputDeviceId { get; set; }
    public string? MonitorDeviceId { get; set; }
    public bool MonitorEnabled { get; set; }
    public bool ConversionEnabled { get; set; } = true;
    public bool PlayToggleSounds { get; set; } = true;
    public string? VoiceKey { get; set; }
    public InferenceBackend Backend { get; set; } = InferenceBackend.Auto;
    public F0Method F0 { get; set; } = F0Method.Rmvpe;
    public LatencyProfile Profile { get; set; } = LatencyProfile.Balanced;
    public int? CustomBlockMs { get; set; }
    public int Threads { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
    public EffectSettings Effects { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public List<SoundboardItem> Soundboard { get; set; } = new();
    public string? RecordingsFolder { get; set; }
    public string Language { get; set; } = "pt-BR";
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Voxium", "settings.json");

    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path)) return Normalize(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Opts) ?? new());
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        { /* arquivo corrompido ou inacessível: volta ao padrão sem derrubar o app */ }
        return new AppSettings();
    }

    /// <summary>JSON editado à mão pode trazer nulos ou valores fora da faixa; corrige para valores seguros.</summary>
    private static AppSettings Normalize(AppSettings s)
    {
        s.Effects ??= new();
        s.Hotkeys ??= new();
        s.Hotkeys.Voices ??= new();
        s.Soundboard ??= new();
        s.Soundboard.RemoveAll(x => x is null || string.IsNullOrWhiteSpace(x.Path));
        s.Threads = Math.Clamp(s.Threads, 1, Environment.ProcessorCount);
        s.Language ??= "pt-BR";
        // enums fora da faixa (número arbitrário no JSON) voltam ao padrão
        var d = new AppSettings();
        if (!Enum.IsDefined(s.Backend)) s.Backend = d.Backend;
        if (!Enum.IsDefined(s.F0)) s.F0 = d.F0;
        if (!Enum.IsDefined(s.Profile)) s.Profile = d.Profile;
        return s;
    }

    public static void Save(AppSettings s, string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Opts));
        File.Move(tmp, path, overwrite: true); // escrita atômica
    }
}
