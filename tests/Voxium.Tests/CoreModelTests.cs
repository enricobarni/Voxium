using Voxium.Core.Conversion;
using Voxium.Core.Settings;
using Voxium.Core.Voices;

namespace Voxium.Tests;

public class SettingsTests
{
    [Fact]
    public void Save_load_roundtrip_and_corrupt_file_falls_back()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vx-{Guid.NewGuid():N}");
        var p = Path.Combine(dir, "settings.json");
        try
        {
            var s = new AppSettings { VoiceKey = "a#1", Profile = LatencyProfile.Quality };
            s.Effects.PitchSemitones = 4;
            s.Soundboard.Add(new SoundboardItem { Name = "x", Path = "y.wav", Hotkey = "Ctrl+1" });
            SettingsStore.Save(s, p);
            var l = SettingsStore.Load(p);
            Assert.Equal("a#1", l.VoiceKey);
            Assert.Equal(LatencyProfile.Quality, l.Profile);
            Assert.Equal(4, l.Effects.PitchSemitones);
            Assert.Single(l.Soundboard);
            File.WriteAllText(p, "{ corrompido");
            Assert.NotNull(SettingsStore.Load(p));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Load_normalizes_nulls_and_out_of_range_values()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vx-{Guid.NewGuid():N}");
        var p = Path.Combine(dir, "settings.json");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(p, """{ "Effects": null, "Hotkeys": null, "Soundboard": [ null, { "Name": "a", "Path": "" } ], "Threads": 999, "Profile": 99, "F0": 7, "Backend": 42 }""");
            var l = SettingsStore.Load(p);
            Assert.NotNull(l.Effects);
            Assert.NotNull(l.Hotkeys);
            Assert.Empty(l.Soundboard);
            Assert.InRange(l.Threads, 1, Environment.ProcessorCount);
            Assert.True(Enum.IsDefined(l.Profile) && Enum.IsDefined(l.F0) && Enum.IsDefined(l.Backend));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Profiles_have_increasing_latency()
    {
        var lo = StreamingConfig.ForProfile(LatencyProfile.LowLatency);
        var mid = StreamingConfig.ForProfile(LatencyProfile.Balanced);
        var hi = StreamingConfig.ForProfile(LatencyProfile.Quality);
        Assert.True(lo.AlgorithmicLatencyMs < mid.AlgorithmicLatencyMs && mid.AlgorithmicLatencyMs < hi.AlgorithmicLatencyMs);
    }
}

public class VoiceLibraryTests
{
    [Fact]
    public void Scan_expands_multi_speaker_and_ignores_invalid()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vx-{Guid.NewGuid():N}");
        try
        {
            var a = Path.Combine(root, "a"); Directory.CreateDirectory(a);
            File.WriteAllText(Path.Combine(a, "model.onnx"), "x");
            File.WriteAllText(Path.Combine(a, "voice.json"), """{"name":"Base","speaker_id":3,"speakers":[3,7,9],"speaker_names":["","Clara"]}""");
            var b = Path.Combine(root, "b"); Directory.CreateDirectory(b);
            File.WriteAllText(Path.Combine(b, "voice.json"), "{}"); // sem model.onnx
            var c = Path.Combine(root, "c"); Directory.CreateDirectory(c);
            File.WriteAllText(Path.Combine(c, "model.onnx"), "x");
            File.WriteAllText(Path.Combine(c, "voice.json"), "{ ruim");
            var lib = new VoiceLibrary(root);
            var e = lib.Entries();
            Assert.Equal(3, e.Count);
            Assert.Equal("a#7", e[1].Key);
            // speaker_names: vazio ou ausente cai no nome numerado; preenchido substitui
            Assert.Equal(new[] { "Base 1", "Clara", "Base 3" }, e.Select(x => x.DisplayName).ToArray());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Import_creates_unique_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vx-{Guid.NewGuid():N}");
        var src = Path.Combine(Path.GetTempPath(), $"vx-{Guid.NewGuid():N}.onnx");
        try
        {
            File.WriteAllText(src, "x");
            var lib = new VoiceLibrary(root);
            var v1 = lib.Import(src, "Minha Voz!", new VoiceInfo());
            var v2 = lib.Import(src, "Minha Voz!", new VoiceInfo());
            Assert.Equal("minha-voz", v1.Id);
            Assert.Equal("minha-voz-2", v2.Id);
            Assert.Equal(2, lib.Scan().Count);
            Assert.Equal(Path.GetFileName(src), v1.Source); // sem origem no template: nome do arquivo
            var v3 = lib.Import(src, "48k", new VoiceInfo { SampleRate = 48000, Hop = 480, Source = "hf:x/y", License = "MIT" });
            var back = lib.Scan().Single(v => v.Id == v3.Id);
            Assert.Equal((48000, 480, "hf:x/y", "MIT"), (back.SampleRate, back.Hop, back.Source, back.License));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); File.Delete(src); }
    }
}
