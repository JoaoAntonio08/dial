using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Dial;

/// <summary>
/// Primeira abertura (ou "Trocar app de música…"): escolhe o serviço. Para o Spotify, oferece
/// também conectar a Web API para as playlists aparecerem no menu.
/// </summary>
public partial class SetupWindow : Window
{
    private readonly Settings _settings;
    private readonly bool _spotifyOnly;
    private readonly Dictionary<ServiceId, Button> _rows = new();
    private ServiceId? _selected;
    private CancellationTokenSource? _cts;

    /// <summary>Serviço escolhido; null se a janela foi fechada sem escolher.</summary>
    public ServiceId? Chosen { get; private set; }

    /// <summary>A Web API do Spotify foi conectada (ou desconectada) nesta janela.</summary>
    public bool SpotifyChanged { get; private set; }

    public SetupWindow(Settings settings, bool spotifyOnly = false, ServiceId? current = null)
    {
        InitializeComponent();
        _settings = settings;
        _spotifyOnly = spotifyOnly;
        RedirectText.Text = SpotifyApi.RedirectUri;
        ClientIdBox.Text = settings.SpotifyClientId;
        BuildRows(current);
        if (current != null) Select(current.Value);
        if (spotifyOnly) ShowSpotifyPage();

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Enter && PickPage.Visibility == Visibility.Visible && _selected != null) { Continue_Click(this, new RoutedEventArgs()); e.Handled = true; }
        };
        Closed += (_, _) => _cts?.Cancel();
    }

    private void BuildRows(ServiceId? current)
    {
        foreach (var info in Services.All)
        {
            var name = new TextBlock { Text = info.Name, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            var note = new TextBlock
            {
                Text = info.Note,
                FontSize = 12.5,
                Foreground = (Brush)FindResource("Muted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            };
            var tag = new TextBlock
            {
                Text = (info.Embedded ? "NO DIAL" : "APP DO PC") + (current == info.Id ? "  ·  ATUAL" : ""),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = info.Embedded ? (Brush)FindResource("Accent") : new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x95)),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(16, 4, 0, 0),
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(name);
            text.Children.Add(note);
            grid.Children.Add(text);
            Grid.SetColumn(tag, 1);
            grid.Children.Add(tag);

            var row = new Button { Style = (Style)FindResource("Row"), Content = grid };
            var id = info.Id;
            row.Click += (_, _) => Select(id);
            row.MouseDoubleClick += (_, _) => { Select(id); Continue_Click(this, new RoutedEventArgs()); };
            _rows[id] = row;
            ServiceList.Children.Add(row);
        }
    }

    private void Select(ServiceId id)
    {
        _selected = id;
        foreach (var (rid, row) in _rows) row.Tag = rid == id ? "on" : null;
        ContinueButton.IsEnabled = true;
        var info = Services.Get(id);
        PickHint.Text = info.Embedded
            ? "Na próxima tela você entra na sua conta."
            : $"Deixe o app do {info.Name} instalado e com a sua conta aberta.";
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        if (_selected == ServiceId.Spotify) ShowSpotifyPage();
        else Finish();
    }

    private void Finish()
    {
        Chosen = _selected;
        DialogResult = true;
    }

    private void ShowSpotifyPage()
    {
        PickPage.Visibility = Visibility.Collapsed;
        SpotifyPage.Visibility = Visibility.Visible;
        SkipButton.Content = _spotifyOnly ? "Fechar" : "Pular";
        DisconnectButton.Visibility = new SpotifyApi(_settings).IsConnected ? Visibility.Visible : Visibility.Collapsed;
        if (DisconnectButton.Visibility == Visibility.Visible) SetStatus("Já conectado. Conecte de novo só se trocou de conta ou de Client ID.");
        ClientId_Changed(this, null!);
        ClientIdBox.Focus();
    }

    private void SetStatus(string text)
    {
        SpotifyStatus.Text = text;
        SpotifyStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (_spotifyOnly) Close();
        else Finish();
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        ConnectButton.IsEnabled = false;
        SkipButton.IsEnabled = false;
        ClientIdBox.IsEnabled = false;
        SetStatus("Autorize o Dial na página do Spotify que abriu no navegador…");
        _cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var api = new SpotifyApi(_settings);
        var ok = await api.ConnectAsync(ClientIdBox.Text, _cts.Token);
        if (!IsLoaded) return;
        Activate();
        ClientIdBox.IsEnabled = true;
        SkipButton.IsEnabled = true;
        if (ok)
        {
            SpotifyChanged = true;
            SetStatus("Conectado.");
            if (_spotifyOnly) DialogResult = true;
            else Finish();
            return;
        }
        ConnectButton.IsEnabled = true;
        SetStatus("Não conectou: " + api.LastError + ".");
    }

    private void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        new SpotifyApi(_settings).Disconnect();
        SpotifyChanged = true;
        DisconnectButton.Visibility = Visibility.Collapsed;
        SetStatus("Desconectado. As playlists saem do menu.");
    }

    private void ClientId_Changed(object sender, TextChangedEventArgs e) =>
        ConnectButton.IsEnabled = ClientIdBox.IsEnabled && ClientIdBox.Text.Trim().Length >= 20;

    private void CopyRedirect_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(SpotifyApi.RedirectUri); CopyButton.Content = "Copiado"; } catch { }
    }

    private void OpenDashboard_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://developer.spotify.com/dashboard") { UseShellExecute = true }); } catch { }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { }
    }
}
