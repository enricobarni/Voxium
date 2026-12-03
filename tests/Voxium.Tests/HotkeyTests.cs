using Voxium.App;

namespace Voxium.Tests;

public class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+V", 0x3u, 0x56u)]
    [InlineData("Shift+F5", 0x4u, 0x74u)]
    [InlineData("Ctrl+Alt+1", 0x3u, 0x31u)]
    public void Parses_valid_gestures(string g, uint mods, uint vk)
    {
        Assert.True(HotkeyManager.TryParse(g, out var m, out var k));
        Assert.Equal(mods, m);
        Assert.Equal(vk, k);
    }

    [Theory]
    [InlineData("Ctrl+Foo")]      // KeyConverter lança para nomes desconhecidos: não pode propagar
    [InlineData("Ctrl+Alt")]      // só modificadores
    [InlineData("")]
    [InlineData(null)]
    [InlineData("+++")]
    public void Invalid_gestures_return_false_without_throwing(string? g)
    {
        Assert.False(HotkeyManager.TryParse(g, out _, out _));
        Assert.False(HotkeyManager.IsHeld(g)); // caminho do push-to-talk (chamado a cada 100 ms)
    }
}
