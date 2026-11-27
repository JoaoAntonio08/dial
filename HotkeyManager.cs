using System.Windows.Input;
using System.Windows.Interop;

namespace CrewRadio;

/// <summary>
/// Atalhos globais (RegisterHotKey do Windows): funcionam com o jogo em foco,
/// sem ler nem injetar nada no processo do jogo.
/// Cada combinação tem um comando "normal" e, opcionalmente, um comando de menu.
/// As combinações que só existem no menu são registradas só enquanto ele está aberto.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private sealed class Binding
    {
        public uint Mods;
        public uint Vk;
        public string Text = "";
        public RadioCommand? Normal;
        public RadioCommand? InMenu;
        public int Id;
        public bool Registered;
    }

    private readonly HwndSource _source;
    private readonly Dictionary<(uint, uint), Binding> _bindings = new();
    private readonly List<string> _failures = new();
    private int _nextId = 0xB000;
    private bool _menuMode;

    public event Action<RadioCommand>? Command;
    public Func<bool>? IsMenuOpen { get; set; }
    public IReadOnlyList<string> Failures => _failures;

    private static readonly RadioCommand[] MenuCommands =
        { RadioCommand.MenuUp, RadioCommand.MenuDown, RadioCommand.MenuSelect, RadioCommand.MenuBack };

    public HotkeyManager()
    {
        var p = new HwndSourceParameters("CrewRadioHotkeys") { ParentWindow = new IntPtr(-3) }; // HWND_MESSAGE
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    public void Load(Dictionary<string, List<string>> keys)
    {
        UnregisterAll();
        _bindings.Clear();
        _failures.Clear();

        foreach (var (cmdName, combos) in keys)
        {
            if (!Enum.TryParse<RadioCommand>(cmdName, true, out var cmd)) continue;
            var isMenu = MenuCommands.Contains(cmd);
            foreach (var combo in combos)
            {
                if (!TryParse(combo, out var mods, out var vk))
                {
                    _failures.Add($"{combo} (não entendi a tecla)");
                    continue;
                }
                if (!_bindings.TryGetValue((mods, vk), out var b))
                {
                    b = new Binding { Mods = mods, Vk = vk, Text = combo, Id = _nextId++ };
                    _bindings[(mods, vk)] = b;
                }
                if (isMenu) b.InMenu = cmd; else b.Normal = cmd;
            }
        }
        Apply();
    }

    public void SetMenuMode(bool open)
    {
        if (_menuMode == open) return;
        _menuMode = open;
        Apply();
    }

    private void Apply()
    {
        foreach (var b in _bindings.Values)
        {
            var want = b.Normal != null || (_menuMode && b.InMenu != null);
            if (want && !b.Registered)
            {
                b.Registered = Native.RegisterHotKey(_source.Handle, b.Id, b.Mods | Native.MOD_NOREPEAT, b.Vk);
                if (!b.Registered && b.Normal != null && !_failures.Contains(b.Text))
                    _failures.Add($"{b.Text} (já usado por outro programa)");
            }
            else if (!want && b.Registered)
            {
                Native.UnregisterHotKey(_source.Handle, b.Id);
                b.Registered = false;
            }
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        var id = wParam.ToInt32();
        var b = _bindings.Values.FirstOrDefault(x => x.Id == id);
        if (b == null) return IntPtr.Zero;
        handled = true;
        var menuOpen = IsMenuOpen?.Invoke() ?? _menuMode;
        var cmd = menuOpen && b.InMenu != null ? b.InMenu : b.Normal;
        if (cmd != null) Command?.Invoke(cmd.Value);
        return IntPtr.Zero;
    }

    public static bool TryParse(string combo, out uint mods, out uint vk)
    {
        mods = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(combo)) return false;
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            var last = i == parts.Length - 1;
            switch (p.ToLowerInvariant())
            {
                case "ctrl" or "control" when !last: mods |= Native.MOD_CONTROL; continue;
                case "alt" when !last: mods |= Native.MOD_ALT; continue;
                case "shift" when !last: mods |= Native.MOD_SHIFT; continue;
                case "win" when !last: mods |= Native.MOD_WIN; continue;
            }
            if (!last) return false;
            var name = p.ToLowerInvariant() switch
            {
                "esc" => "Escape",
                "plus" => "Add",
                "minus" => "Subtract",
                "del" => "Delete",
                "pgup" => "PageUp",
                "pgdn" => "PageDown",
                _ => p,
            };
            if (name.Length == 1 && char.IsDigit(name[0])) name = "D" + name;
            if (!Enum.TryParse<Key>(name, true, out var key) || key == Key.None) return false;
            vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            return vk != 0;
        }
        return false;
    }

    private void UnregisterAll()
    {
        foreach (var b in _bindings.Values.Where(b => b.Registered))
        {
            Native.UnregisterHotKey(_source.Handle, b.Id);
            b.Registered = false;
        }
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.Dispose();
    }
}
