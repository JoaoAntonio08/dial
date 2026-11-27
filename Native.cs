using System.Runtime.InteropServices;

namespace CrewRadio;

internal static class Native
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
    public const int WM_HOTKEY = 0x0312;

    /// <summary>Clique e teclado atravessam o overlay e ele nunca pega o foco do jogo.</summary>
    /// <summary>Tira/põe a janela do Alt+Tab (o player fica fora da tela, mas "visível" para o navegador).</summary>
    public static void SetToolWindow(IntPtr hwnd, bool on)
    {
        if (hwnd == IntPtr.Zero) return;
        var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        ex = on ? ex | WS_EX_TOOLWINDOW : ex & ~WS_EX_TOOLWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    public static void MakeClickThrough(IntPtr hwnd)
    {
        var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        ex |= WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private const uint LWA_ALPHA = 0x2;

    /// <summary>Janela opaca (com WebView2 dentro) que não pega foco, deixa o clique passar e aceita fade.</summary>
    public static void MakeFadingClickThrough(IntPtr hwnd)
    {
        var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        // Sem WS_EX_LAYERED: o WebView2 não desenha dentro de janela "layered" (fica preto).
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
        var round = 2; // DWMWCP_ROUND (Windows 11)
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
    }

    public static void SetAlpha(IntPtr hwnd, byte alpha) => SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA);

    public static void ForceTopmost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    // ---------------- XInput (só leitura do estado do controle) ----------------

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX, ThumbLY, ThumbRX, ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern int XInputGetState14(int index, out XInputState state);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static extern int XInputGetState910(int index, out XInputState state);

    private static int _xinputLib; // 0 = ainda não testado, 1 = 1_4, 2 = 9_1_0, -1 = nenhum

    public static bool TryGetPad(int index, out XInputState state)
    {
        state = default;
        try
        {
            if (_xinputLib == 0 || _xinputLib == 1)
            {
                try
                {
                    var r = XInputGetState14(index, out state);
                    _xinputLib = 1;
                    return r == 0;
                }
                catch (DllNotFoundException) { _xinputLib = 2; }
                catch (EntryPointNotFoundException) { _xinputLib = 2; }
            }
            if (_xinputLib == 2)
                return XInputGetState910(index, out state) == 0;
        }
        catch { _xinputLib = -1; }
        return false;
    }
}
