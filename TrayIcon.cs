using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using WinForms = System.Windows.Forms;

namespace Dial;

/// <summary>Ícone perto do relógio, com o menu de controle da rádio.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;

    public event Action? OpenPlayer;
    public event Action? OpenMenu;
    public event Action<RadioCommand>? Command;
    public event Action? ReloadPlaylists;
    public event Action? EditSettings;
    public event Action? ReloadSettings;
    public event Action? Exit;
    public event Action<bool>? SteamModeChanged;
    public event Action? SteamHelp;
    public event Action? ChangeService;
    public event Action? ConnectSpotify;

    private readonly WinForms.ToolStripMenuItem _steamItem;
    private readonly WinForms.ToolStripMenuItem? _spotifyItem;
    private readonly WinForms.ToolStripMenuItem _reloadItem;
    private bool _suppress;

    public TrayIcon(ServiceInfo service, string openLabel)
    {
        _icon = new WinForms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = "Dial",
            Visible = true,
        };

        var menu = new WinForms.ContextMenuStrip();
        var title = new WinForms.ToolStripMenuItem("Dial  ·  " + service.Name) { Enabled = false };
        menu.Items.Add(title);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Tocar / pausar", null, (_, _) => Command?.Invoke(RadioCommand.TogglePlay));
        menu.Items.Add("Próxima música", null, (_, _) => Command?.Invoke(RadioCommand.Next));
        menu.Items.Add("Música anterior", null, (_, _) => Command?.Invoke(RadioCommand.Previous));
        menu.Items.Add("Abrir menu da rádio (overlay)", null, (_, _) => OpenMenu?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(service.Embedded ? openLabel + " / fazer login" : openLabel, null, (_, _) => OpenPlayer?.Invoke());
        _reloadItem = new WinForms.ToolStripMenuItem("Recarregar playlists", null, (_, _) => ReloadPlaylists?.Invoke());
        menu.Items.Add(_reloadItem);
        if (service.Id == ServiceId.Spotify)
        {
            _spotifyItem = new WinForms.ToolStripMenuItem("Conectar playlists do Spotify…", null, (_, _) => ConnectSpotify?.Invoke());
            menu.Items.Add(_spotifyItem);
        }
        else if (!service.Embedded)
        {
            _reloadItem.Visible = false; // Apple Music: sem lista de playlists
        }
        menu.Items.Add("Trocar app de música…", null, (_, _) => ChangeService?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        _steamItem = new WinForms.ToolStripMenuItem("Controle pelo Steam Input (o jogo não recebe os botões)") { CheckOnClick = true };
        _steamItem.CheckedChanged += (_, _) => { if (!_suppress) SteamModeChanged?.Invoke(_steamItem.Checked); };
        menu.Items.Add(_steamItem);
        menu.Items.Add("Como configurar o Steam Input…", null, (_, _) => SteamHelp?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Editar atalhos e configurações…", null, (_, _) => EditSettings?.Invoke());
        menu.Items.Add("Aplicar configurações editadas", null, (_, _) => ReloadSettings?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => Exit?.Invoke());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => OpenPlayer?.Invoke();
    }

    /// <summary>Spotify: troca o texto do item conforme a Web API estiver conectada.</summary>
    public void SetSpotifyConnected(bool on)
    {
        if (_spotifyItem == null) return;
        _spotifyItem.Text = on ? "Playlists do Spotify (conectado)…" : "Conectar playlists do Spotify…";
        _reloadItem.Visible = on;
    }

    /// <summary>Marca/desmarca sem disparar o evento.</summary>
    public void SetSteamChecked(bool on)
    {
        _suppress = true;
        _steamItem.Checked = on;
        _suppress = false;
    }

    public void Notify(string title, string text)
    {
        _icon.BalloonTipTitle = title;
        _icon.BalloonTipText = text;
        _icon.ShowBalloonTip(5000);
    }

    public void SetTooltip(string text)
    {
        // NotifyIcon.Text aceita no máximo 127 caracteres
        _icon.Text = text.Length > 120 ? text[..120] + "…" : text;
    }

    /// <summary>
    /// Ícone do tray (Assets\DialTray.ico) no tamanho certo para a escala da tela: o .ico traz versões
    /// desenhadas para 16, 20, 24 e 32 px, então não fica borrado em 125% ou 150%.
    /// </summary>
    private static Icon LoadTrayIcon()
    {
        try
        {
            using var s = typeof(TrayIcon).Assembly.GetManifestResourceStream("Dial.Tray.ico");
            if (s != null) return new Icon(s, WinForms.SystemInformation.SmallIconSize);
        }
        catch { /* recurso faltando: desenha na hora */ }
        return BuildIcon();
    }

    public static Icon BuildIcon()
    {
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using var bg = new LinearGradientBrush(new Rectangle(0, 0, 64, 64), Color.FromArgb(255, 45, 85), Color.FromArgb(170, 16, 50), 45f);
            g.FillEllipse(bg, 2, 2, 60, 60);
            using var font = new Font("Segoe UI Symbol", 30, FontStyle.Bold, GraphicsUnit.Pixel);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("♪", font, Brushes.White, new RectangleF(0, 2, 64, 60), sf);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
