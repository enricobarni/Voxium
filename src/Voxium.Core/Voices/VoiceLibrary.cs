using System.Text.Json;
using System.Text.Json.Serialization;

namespace Voxium.Core.Voices;

/// <summary>Metadados de uma voz (<c>voice.json</c>) gerados por tools/model-prep ou pela importação.</summary>
public sealed record VoiceInfo
{
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("speaker_id")] public int SpeakerId { get; init; }
    [JsonPropertyName("speakers")] public int[]? Speakers { get; init; }
    /// <summary>Nomes exibidos, na ordem de <see cref="Speakers"/>; item ausente ou vazio cai no nome numerado.</summary>
    [JsonPropertyName("speaker_names")] public string[]? SpeakerNames { get; init; }
    [JsonPropertyName("sample_rate")] public int SampleRate { get; init; } = 40000;
    [JsonPropertyName("hop")] public int Hop { get; init; } = 400;
    [JsonPropertyName("feature_dim")] public int FeatureDim { get; init; } = 768;
    [JsonPropertyName("version")] public string Version { get; init; } = "v2";
    [JsonPropertyName("f0")] public bool F0 { get; init; } = true;
    [JsonPropertyName("streaming")] public bool Streaming { get; init; }
    [JsonPropertyName("license")] public string? License { get; init; }
    [JsonPropertyName("source")] public string? Source { get; init; }
    [JsonPropertyName("tags")] public string[]? Tags { get; init; }
    [JsonPropertyName("onnx_sha256")] public string? OnnxSha256 { get; init; }

    [JsonIgnore] public string Id { get; init; } = "";
    [JsonIgnore] public string Directory { get; init; } = "";
    [JsonIgnore] public string ModelPath => Path.Combine(Directory, "model.onnx");
}

/// <summary>Uma "voz selecionável": um modelo + um speaker id (modelos multi-locutor geram várias entradas).</summary>
public sealed record VoiceEntry(VoiceInfo Model, int SpeakerId, string DisplayName)
{
    public string Key => $"{Model.Id}#{SpeakerId}";
}

public sealed class VoiceLibrary
{
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public string Root { get; }

    public VoiceLibrary(string root) { Root = root; }

    public IReadOnlyList<VoiceInfo> Scan()
    {
        var list = new List<VoiceInfo>();
        if (!System.IO.Directory.Exists(Root)) return list;
        foreach (var dir in System.IO.Directory.EnumerateDirectories(Root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var meta = Path.Combine(dir, "voice.json");
            if (!File.Exists(meta) || !File.Exists(Path.Combine(dir, "model.onnx"))) continue;
            try
            {
                var v = JsonSerializer.Deserialize<VoiceInfo>(File.ReadAllText(meta), Json);
                if (v == null) continue;
                list.Add(v with { Id = Path.GetFileName(dir), Directory = dir, Name = string.IsNullOrWhiteSpace(v.Name) ? Path.GetFileName(dir) : v.Name });
            }
            catch (JsonException) { /* voice.json inválido: ignorado */ }
        }
        return list;
    }

    public IReadOnlyList<VoiceEntry> Entries()
    {
        var res = new List<VoiceEntry>();
        foreach (var v in Scan())
        {
            var spk = v.Speakers is { Length: > 0 } ? v.Speakers : [v.SpeakerId];
            for (int i = 0; i < spk.Length; i++)
            {
                string? named = v.SpeakerNames is { } n && i < n.Length && !string.IsNullOrWhiteSpace(n[i]) ? n[i].Trim() : null;
                res.Add(new VoiceEntry(v, spk[i], named ?? (spk.Length > 1 ? $"{v.Name} {i + 1}" : v.Name)));
            }
        }
        return res;
    }

    /// <summary>Importa um modelo .onnx já validado (a validação de entradas fica na camada de inferência).</summary>
    public VoiceInfo Import(string onnxPath, string name, VoiceInfo template)
    {
        string id = Slug(name);
        string dir = Path.Combine(Root, id);
        for (int n = 2; System.IO.Directory.Exists(dir); n++) dir = Path.Combine(Root, $"{id}-{n}");
        System.IO.Directory.CreateDirectory(dir);
        File.Copy(onnxPath, Path.Combine(dir, "model.onnx"));
        var info = template with { Name = name, Id = Path.GetFileName(dir), Directory = dir, Source = template.Source ?? Path.GetFileName(onnxPath) };
        File.WriteAllText(Path.Combine(dir, "voice.json"), JsonSerializer.Serialize(info, Json));
        return info;
    }

    public static string Slug(string s)
    {
        var chars = s.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length == 0 ? "voz" : slug;
    }
}
