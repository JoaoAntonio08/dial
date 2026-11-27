using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Dial;

/// <summary>
/// Tudo o que aparece por cima do jogo: o menu da rádio (faixa de capas no topo, centralizada)
/// e o aviso "tocando agora". Janela transparente, sempre no topo, deixa o clique passar
/// e não rouba o foco do jogo (WS_EX_NOACTIVATE). Não toca no processo do jogo.
/// </summary>
public partial class OverlayWindow : Window
{
    private const double TileSize = 124;
    private const double TileGap = 18;
    private const double Step = TileSize + TileGap;
    private const int Reach = 4; // quadrados de cada lado do selecionado

    private readonly DispatcherTimer _hideTimer = new();
    private readonly DispatcherTimer _topmostTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Dictionary<string, ImageSource> _images = new();
    private bool _cardShown;
    private bool _pinned;
    private bool _menuShown;
    private string _cardArt = "";
    private string _glyphMode = "";

    public bool CardVisible => _cardShown;
    public bool MenuVisible => _menuShown;

    public OverlayWindow()
    {
        InitializeComponent();
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); HideCard(); };
        _topmostTimer.Tick += (_, _) => Native.ForceTopmost(new WindowInteropHelper(this).Handle);
        FitToScreen();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Native.MakeClickThrough(new WindowInteropHelper(this).Handle);
    }

    private void FitToScreen()
    {
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        // desenhado em 1080p: escala junto com a tela (1440p, 4K...)
        var s = Math.Clamp(Height / 1080.0, 0.7, 2.5);
        UiScale.ScaleX = UiScale.ScaleY = s;
    }

    public void ApplyPosition(string pos)
    {
        (Card.HorizontalAlignment, Card.VerticalAlignment) = pos switch
        {
            "TopLeft" => (HorizontalAlignment.Left, VerticalAlignment.Top),
            "TopRight" => (HorizontalAlignment.Right, VerticalAlignment.Top),
            "BottomCenter" => (HorizontalAlignment.Center, VerticalAlignment.Bottom),
            _ => (HorizontalAlignment.Center, VerticalAlignment.Top),
        };
        Card.Margin = pos switch
        {
            "BottomCenter" => new Thickness(0, 0, 0, 120),
            "TopLeft" or "TopRight" => new Thickness(56, 48, 56, 0),
            _ => new Thickness(0, 40, 0, 0),
        };
    }

    /// <summary>Enquanto o menu está aberto o card não some sozinho.</summary>
    public void SetPinned(bool pinned, double seconds)
    {
        _pinned = pinned;
        if (pinned) _hideTimer.Stop();
        else if (_cardShown) RestartTimer(seconds);
    }

    private void RestartTimer(double seconds)
    {
        _hideTimer.Stop();
        _hideTimer.Interval = TimeSpan.FromSeconds(Math.Max(1.5, seconds));
        if (!_pinned) _hideTimer.Start();
    }

    // ---------------------------------------------------------------- visibilidade

    private void EnsureWindow()
    {
        if (!IsVisible)
        {
            FitToScreen();
            Show();
        }
        Native.ForceTopmost(new WindowInteropHelper(this).Handle);
        _topmostTimer.Start();
    }

    private void HideWindowIfIdle()
    {
        if (_cardShown || _menuShown) return;
        _topmostTimer.Stop();
        Hide();
    }

    private static void Animate(UIElement el, TranslateTransform shift, bool show, Action? done = null, double dy = -14)
    {
        var dur = TimeSpan.FromMilliseconds(show ? 240 : 180);
        var ease = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };
        var fade = new DoubleAnimation(show ? 1 : 0, dur) { EasingFunction = ease };
        if (done != null) fade.Completed += (_, _) => done();
        var move = new DoubleAnimation(show ? 0 : dy, dur) { EasingFunction = ease };
        if (show) shift.Y = dy;
        el.BeginAnimation(OpacityProperty, fade);
        shift.BeginAnimation(TranslateTransform.YProperty, move);
    }

    private static void Fade(UIElement el, double to, int ms) =>
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)));

    // ---------------------------------------------------------------- menu da rádio

    public void ShowMenu(MenuView view)
    {
        EnsureWindow();
        // o menu ocupa o topo: o aviso "tocando agora" sai da frente
        _pinned = false;
        _hideTimer.Stop();
        if (_cardShown)
        {
            _cardShown = false;
            Card.BeginAnimation(OpacityProperty, null);
            Card.Opacity = 0;
        }
        RenderMenu(view, 0);
        if (!_menuShown)
        {
            _menuShown = true;
            Fade(Scrim, 1, 220);
            Animate(Menu, MenuShift, show: true, dy: -18);
        }
    }

    public void UpdateMenu(MenuView view, int moved = 0)
    {
        if (!_menuShown) return;
        RenderMenu(view, moved);
    }

    public void HideMenu()
    {
        if (!_menuShown) return;
        _menuShown = false;
        Fade(Scrim, 0, 180);
        Animate(Menu, MenuShift, show: false, dy: -18, done: () =>
        {
            if (_menuShown) return;
            Tiles.Children.Clear();
            HideWindowIfIdle();
        });
    }

    private void RenderMenu(MenuView v, int moved)
    {
        BuildGlyphs(v.PadGlyphs);

        var n = v.Items.Count;
        Tiles.Children.Clear();
        if (n > 0)
        {
            var center = (Viewport.Width - TileSize) / 2;
            // sem repetir quadrado quando há poucas playlists
            var left = Math.Min(Reach, (n - 1) / 2);
            var right = Math.Min(Reach, n - 1 - left);
            // ±4 fica fora da área visível: serve de "reserva" para a faixa deslizar
            for (var off = -left; off <= right; off++)
            {
                var i = ((v.Index + off) % n + n) % n;
                var tile = BuildTile(v.Items[i], off == 0);
                Canvas.SetLeft(tile, center + off * Step);
                Canvas.SetTop(tile, (Viewport.Height - TileSize) / 2);
                Tiles.Children.Add(tile);
            }
        }

        // desliza a faixa: começa deslocada de onde estava e volta ao centro
        if (moved != 0 && Math.Abs(moved) < n)
        {
            var anim = new DoubleAnimation(Math.Sign(moved) * Step, 0, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            StripShift.BeginAnimation(TranslateTransform.XProperty, anim);
        }
        else if (moved == 0)
        {
            StripShift.BeginAnimation(TranslateTransform.XProperty, null);
            StripShift.X = 0;
        }

        // textos (caixa alta, estilo rádio de jogo)
        var sel = n > 0 && v.Index >= 0 && v.Index < n ? v.Items[v.Index] : null;
        if (sel == null)
        {
            SelTitle.Text = "RÁDIO";
            SelLine2.Text = "";
            SelLine3.Text = "";
        }
        else
        {
            SelTitle.Text = sel.Title.ToUpperInvariant();
            if (sel.Kind == "playlist" && sel.Playing && v.NowTitle.Length > 0)
            {
                SelLine2.Text = v.NowTitle.ToUpperInvariant();
                SelLine3.Text = v.NowArtist.ToUpperInvariant();
            }
            else if (sel.Kind == "shuffle")
            {
                SelLine2.Text = sel.On ? "LIGADO" : "DESLIGADO";
                SelLine3.Text = sel.Subtitle.ToUpperInvariant();
            }
            else
            {
                SelLine2.Text = sel.Subtitle.ToUpperInvariant();
                SelLine3.Text = "";
            }
        }
        SelLine2.Visibility = SelLine2.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelLine3.Visibility = SelLine3.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = v.Status;
        StatusText.Visibility = v.Status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        VolumeRow.Visibility = v.Volume >= 0 ? Visibility.Visible : Visibility.Hidden;
        if (v.Volume >= 0) SetVolume(v.Volume);
    }

    public void SetVolume(int volume)
    {
        var w = 230 * Math.Clamp(volume, 0, 100) / 100.0;
        VolumeFill.BeginAnimation(WidthProperty, new DoubleAnimation(w, TimeSpan.FromMilliseconds(140)));
    }

    private FrameworkElement BuildTile(MenuTile t, bool selected)
    {
        var g = new Grid { Width = TileSize, Height = TileSize, ClipToBounds = false };
        var face = new Grid { ClipToBounds = true };

        var img = t.Kind == "playlist" ? LoadImage(t.Cover) : null;
        if (img != null)
        {
            face.Children.Add(new Border { Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill } });
        }
        else if (t.Kind == "playlist")
        {
            // sem capa: cor sólida derivada do nome + iniciais
            face.Children.Add(new Border { Background = new SolidColorBrush(ColorFor(t.Title)) });
            face.Children.Add(new TextBlock
            {
                Text = Initials(t.Title),
                FontFamily = (FontFamily)FindResource("Cond"),
                FontSize = 46,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        else
        {
            face.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x18)) });
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = t.Kind == "shuffle" ? "" : "",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 38,
                Foreground = t.Kind == "shuffle" && !t.On ? new SolidColorBrush(Color.FromArgb(0x80, 255, 255, 255)) : Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            stack.Children.Add(new TextBlock
            {
                Text = t.Kind == "shuffle" ? (t.On ? "ALEATÓRIO ON" : "ALEATÓRIO OFF") : t.Title.ToUpperInvariant(),
                FontFamily = (FontFamily)FindResource("Cond"),
                FontSize = 15,
                Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0),
            });
            face.Children.Add(stack);
        }

        if (t.Playing)
        {
            // etiqueta "no ar" na playlist que está tocando
            face.Children.Add(new Border
            {
                Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(6),
                Padding = new Thickness(5, 1, 5, 1),
                Child = new TextBlock
                {
                    Text = "NO AR",
                    FontFamily = (FontFamily)FindResource("Cond"),
                    FontSize = 12,
                    Foreground = Brushes.Black,
                },
            });
        }

        g.Children.Add(face);
        if (selected)
        {
            g.Children.Add(new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(3), Margin = new Thickness(-5) });
        }
        else
        {
            g.Opacity = 0.5;
            g.RenderTransformOrigin = new Point(0.5, 0.5);
            g.RenderTransform = new ScaleTransform(0.88, 0.88);
        }
        return g;
    }

    private static Color ColorFor(string s)
    {
        // tons sóbrios (nada neon)
        Color[] palette =
        {
            Color.FromRgb(0x3A, 0x4A, 0x5C), Color.FromRgb(0x5C, 0x3A, 0x3A), Color.FromRgb(0x3A, 0x5C, 0x48),
            Color.FromRgb(0x5A, 0x4E, 0x34), Color.FromRgb(0x48, 0x3A, 0x5C), Color.FromRgb(0x2E, 0x50, 0x58),
        };
        var h = 0;
        foreach (var c in s) h = h * 31 + c;
        return palette[(h & 0x7fffffff) % palette.Length];
    }

    private static string Initials(string s)
    {
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToArray();
        if (words.Length == 0) return "♪";
        var r = words.Length == 1 ? words[0][..Math.Min(2, words[0].Length)] : $"{words[0][0]}{words[1][0]}";
        return r.ToUpperInvariant();
    }

    // botões de comando (círculo para A/B, pílula para LB/RB e teclas)
    private void BuildGlyphs(bool pad)
    {
        var mode = pad ? "pad" : "kb";
        if (_glyphMode == mode) return;
        _glyphMode = mode;

        BackHint.Children.Clear();
        BackHint.Children.Add(Key(pad ? "B" : "ESC", pad));
        BackHint.Children.Add(Label("FECHAR"));

        SelectHint.Children.Clear();
        SelectHint.Children.Add(Key(pad ? "A" : "ENTER", pad));
        SelectHint.Children.Add(Label("TOCAR"));

        VolDownKey.Child = Key(pad ? "LB" : "−", false);
        VolUpKey.Child = Key(pad ? "RB" : "+", false);
    }

    private FrameworkElement Key(string text, bool round)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = (FontFamily)FindResource("Cond"),
            FontSize = 15,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xE6, 255, 255, 255)),
            BorderThickness = new Thickness(1.6),
            CornerRadius = new CornerRadius(round ? 13 : 4),
            MinWidth = 26,
            Height = 26,
            Padding = new Thickness(round ? 0 : 6, 0, round ? 0 : 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb,
        };
    }

    private TextBlock Label(string text) => new()
    {
        Text = text,
        FontFamily = (FontFamily)FindResource("Cond"),
        FontSize = 17,
        Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 255, 255, 255)),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 1, 0, 0),
    };

    // ---------------------------------------------------------------- card "tocando agora"

    public void ShowCard(PlayerState st, double seconds, string? note = null, string? label = null)
    {
        if (_menuShown) return; // o menu já mostra o que está tocando
        UpdateCard(st);
        NoteText.Text = (note ?? "").ToUpperInvariant();
        if (label != null) LabelText.Text = label.ToUpperInvariant();
        EnsureWindow();
        if (!_cardShown)
        {
            _cardShown = true;
            Animate(Card, CardShift, show: true);
        }
        RestartTimer(seconds);
    }

    public void SetCardLabel(string label) => LabelText.Text = label.ToUpperInvariant();

    public void UpdateCard(PlayerState st)
    {
        if (!string.IsNullOrEmpty(st.Title))
        {
            TitleText.Text = st.Title.ToUpperInvariant();
            ArtistText.Text = (string.IsNullOrEmpty(st.Album) || st.Album == st.Artist ? st.Artist : $"{st.Artist}  ·  {st.Album}").ToUpperInvariant();
        }
        else
        {
            TitleText.Text = st.HasPlayer && !st.LoggedIn ? "ENTRE NA SUA CONTA" : "NADA TOCANDO";
            ArtistText.Text = st.HasPlayer && !st.LoggedIn
                ? "ABRA O PLAYER PELO ÍCONE ♪ E FAÇA LOGIN"
                : "ABRA A RÁDIO PARA ESCOLHER UMA PLAYLIST";
        }
        StateGlyph.Text = st.Playing ? "" : "";

        if (st.Art != _cardArt)
        {
            _cardArt = st.Art;
            var img = LoadImage(st.Art);
            ArtBox.Background = img == null ? null : new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        }

        var frac = st.Duration > 0 ? Math.Clamp(st.Time / st.Duration, 0, 1) : 0;
        ProgressFill.Width = 470 * frac;
        TimeText.Text = st.Duration > 0 ? Fmt(st.Time) : "";
        DurationText.Text = st.Duration > 0 ? Fmt(st.Duration) : "";
    }

    public void HideCard()
    {
        if (!_cardShown || _pinned) return;
        _cardShown = false;
        Animate(Card, CardShift, show: false, done: () =>
        {
            if (_cardShown) return;
            HideWindowIfIdle();
        });
    }

    private static string Fmt(double s)
    {
        if (double.IsNaN(s) || s < 0) s = 0;
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private ImageSource? LoadImage(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (_images.TryGetValue(url, out var cached)) return cached;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = url.IndexOf(',');
                bmp.StreamSource = new MemoryStream(Convert.FromBase64String(url[(comma + 1)..]));
            }
            else
            {
                bmp.UriSource = new Uri(url);
            }
            bmp.DecodePixelWidth = 248;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            if (bmp.CanFreeze && !bmp.IsDownloading) bmp.Freeze();
            if (_images.Count > 300) _images.Clear();
            _images[url] = bmp;
            return bmp;
        }
        catch { return null; }
    }
}
