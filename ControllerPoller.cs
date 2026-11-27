using System.Windows.Threading;

namespace CrewRadio;

/// <summary>
/// Modo XInput: lê o controle direto (só leitura — o jogo TAMBÉM recebe os botões).
/// Normal: segure o botão modificador (padrão: Back/View) +
///   → próxima · ← anterior · ↓ play/pause · ↑ abre o menu · RB vol+ · LB vol-
/// Com o menu aberto: ←/→ (ou ↑/↓) troca de card · A toca · B fecha.
/// Para o jogo NÃO receber esses botões, use o modo Steam Input (ver LEIA-ME).
/// </summary>
public sealed class ControllerPoller : IDisposable
{
    [Flags]
    private enum Btn : ushort
    {
        Up = 0x0001, Down = 0x0002, Left = 0x0004, Right = 0x0008,
        Start = 0x0010, Back = 0x0020, LThumb = 0x0040, RThumb = 0x0080,
        LB = 0x0100, RB = 0x0200, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000,
    }

    private const Btn PrevNav = Btn.Left | Btn.Up;
    private const Btn NextNav = Btn.Right | Btn.Down;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly ushort _modifier;
    private readonly ushort[] _prev = new ushort[4];
    private readonly DateTime[] _nextProbe = new DateTime[4];
    private readonly bool[] _connected = new bool[4];

    // auto-repetição ao segurar o direcional no menu
    private Btn _heldNav;
    private DateTime _repeatAt;

    public event Action<RadioCommand>? Command;
    public Func<bool>? IsMenuOpen { get; set; }

    public ControllerPoller(string modifier)
    {
        _modifier = ParseModifier(modifier);
        _timer.Tick += (_, _) => Poll();
    }

    public static string Describe(string modifier) => modifier.Replace("+", " + ");

    private static ushort ParseModifier(string text)
    {
        ushort mask = 0;
        foreach (var part in (text ?? "Back").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = part.ToLowerInvariant() switch
            {
                "view" or "select" or "share" or "create" => "Back",
                "menu" or "options" => "Start",
                "l3" => "LThumb",
                "r3" => "RThumb",
                "l1" => "LB",
                "r1" => "RB",
                _ => part,
            };
            if (Enum.TryParse<Btn>(p, true, out var b)) mask |= (ushort)b;
        }
        return mask == 0 ? (ushort)Btn.Back : mask;
    }

    public void Start() => _timer.Start();

    private void Poll()
    {
        var now = DateTime.Now;
        for (var i = 0; i < 4; i++)
        {
            // Controle desconectado: só testa de novo a cada 2s (a chamada é lenta)
            if (!_connected[i] && now < _nextProbe[i]) continue;
            if (!Native.TryGetPad(i, out var st))
            {
                _connected[i] = false;
                _nextProbe[i] = now.AddSeconds(2);
                _prev[i] = 0;
                continue;
            }
            _connected[i] = true;
            var cur = st.Gamepad.Buttons;
            var pressed = (ushort)(cur & ~_prev[i]);
            _prev[i] = cur;
            Handle((Btn)cur, (Btn)pressed, now);
        }
    }

    private void Fire(RadioCommand c) => Command?.Invoke(c);

    private void Handle(Btn cur, Btn pressed, DateTime now)
    {
        var mod = (Btn)_modifier;
        var modHeld = (cur & mod) == mod;
        var menuOpen = IsMenuOpen?.Invoke() ?? false;

        if (menuOpen)
        {
            if (modHeld && pressed.HasFlag(Btn.Up)) { Fire(RadioCommand.Menu); return; }
            if ((pressed & PrevNav) != 0) { Fire(RadioCommand.MenuUp); _heldNav = pressed & PrevNav; _repeatAt = now.AddMilliseconds(380); }
            else if ((pressed & NextNav) != 0) { Fire(RadioCommand.MenuDown); _heldNav = pressed & NextNav; _repeatAt = now.AddMilliseconds(380); }
            else if (_heldNav != 0 && (cur & _heldNav) != 0 && now >= _repeatAt)
            {
                Fire((_heldNav & PrevNav) != 0 ? RadioCommand.MenuUp : RadioCommand.MenuDown);
                _repeatAt = now.AddMilliseconds(260);
            }
            if (_heldNav != 0 && (cur & _heldNav) == 0) _heldNav = 0;

            if (pressed.HasFlag(Btn.A)) Fire(RadioCommand.MenuSelect);
            if (pressed.HasFlag(Btn.B)) Fire(RadioCommand.MenuBack);
            return;
        }

        _heldNav = 0;
        if (!modHeld) return;
        // Só reage aos botões que NÃO fazem parte do modificador
        var p = pressed & ~mod;
        if (p.HasFlag(Btn.Right)) Fire(RadioCommand.Next);
        if (p.HasFlag(Btn.Left)) Fire(RadioCommand.Previous);
        if (p.HasFlag(Btn.Down)) Fire(RadioCommand.TogglePlay);
        if (p.HasFlag(Btn.Up)) Fire(RadioCommand.Menu);
        if (p.HasFlag(Btn.RB)) Fire(RadioCommand.VolumeUp);
        if (p.HasFlag(Btn.LB)) Fire(RadioCommand.VolumeDown);
    }

    public void Dispose() => _timer.Stop();
}
