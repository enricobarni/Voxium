using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Voxium.App;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Raise(name); return true;
    }
}

public sealed class RelayCommand(Action<object?> run, Func<object?, bool>? can = null) : ICommand
{
    public RelayCommand(Action run) : this(_ => run()) { }
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? p) => can?.Invoke(p) ?? true;
    public void Execute(object? p) => run(p);
}

/// <summary>Atalhos globais via RegisterHotKey (funcionam com o jogo/Discord em primeiro plano).</summary>
public sealed class HotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private readonly IntPtr _hwnd;
    private readonly HwndSource _src;
    private readonly Dictionary<int, Action> _actions = new();
    private int _next = 0xB000;

    public HotkeyManager(Window w)
    {
        _hwnd = new WindowInteropHelper(w).EnsureHandle();
        _src = HwndSource.FromHwnd(_hwnd);
        _src.AddHook(Hook);
    }

    /// <summary>Formato: "Ctrl+Alt+V", "Shift+F5". Retorna false se inválido ou já usado por outro programa.</summary>
    public bool Register(string? gesture, Action action)
    {
        if (!TryParse(gesture, out uint mods, out uint vk)) return false;
        int id = _next++;
        if (!RegisterHotKey(_hwnd, id, mods | 0x4000 /* MOD_NOREPEAT */, vk)) return false;
        _actions[id] = action;
        return true;
    }

    public void Clear()
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(_hwnd, id);
        _actions.Clear();
    }

    public static bool TryParse(string? gesture, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        if (string.IsNullOrWhiteSpace(gesture)) return false;
        foreach (var raw in gesture.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= 0x2; break;
                case "alt": mods |= 0x1; break;
                case "shift": mods |= 0x4; break;
                case "win": mods |= 0x8; break;
                default:
                    string k = raw.Length == 1 && char.IsDigit(raw[0]) ? "D" + raw : raw;
                    Key key;
                    try { if (new KeyConverter().ConvertFromInvariantString(k) is not Key kk) return false; key = kk; }
                    catch (Exception) { return false; } // KeyConverter lança para nomes desconhecidos ("Ctrl+Foo")
                    vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                    if (vk == 0) return false;
                    break;
            }
        }
        return vk != 0;
    }

    /// <summary>Estado físico da tecla (para push-to-talk, que precisa de "solto").</summary>
    public static bool IsHeld(string? gesture)
    {
        if (!TryParse(gesture, out uint mods, out uint vk)) return false;
        bool Down(int k) => (GetAsyncKeyState(k) & 0x8000) != 0;
        if ((mods & 0x2) != 0 && !Down(0x11)) return false;
        if ((mods & 0x1) != 0 && !Down(0x12)) return false;
        if ((mods & 0x4) != 0 && !Down(0x10)) return false;
        return Down((int)vk);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WM_HOTKEY && _actions.TryGetValue(w.ToInt32(), out var a)) { a(); handled = true; }
        return IntPtr.Zero;
    }

    public void Dispose() { Clear(); _src.RemoveHook(Hook); }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
}

public static class DarkTitleBar
{
    public static void Apply(Window w)
    {
        var h = new WindowInteropHelper(w).EnsureHandle();
        int on = 1;
        DwmSetWindowAttribute(h, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        int caption = 0x00151110; // COLORREF (BGR) = #101115
        DwmSetWindowAttribute(h, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR (Win11)
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
