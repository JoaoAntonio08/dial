using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Dial;

/// <summary>
/// Janela que hospeda o player oficial do serviço (YouTube Music, Deezer ou SoundCloud) num WebView2.
/// Fica fora da tela enquanto você joga ou trabalha; o áudio continua tocando.
/// </summary>
public partial class PlayerWindow : Window, IMusicSource
{
    private readonly WebServiceSpec _spec;
    private string Home => _spec.Home;
    private string ServiceName => _spec.Service.Name;

    public ServiceInfo Service => _spec.Service;
    public bool HasLibrary => true;
    public string OpenLabel => "Abrir player";
    public IReadOnlyList<PlaylistItem> BuiltInPlaylists => _spec.BuiltIn;
    public string LoginHint => _spec.LoginHint;

    public event Action<PlayerState>? PlayerStateChanged;
    public event Action? BridgeReady;
    public event Action<string>? PlayFailed;

    public bool IsReady { get; private set; }
    public bool AllowClose { get; set; }
    public PlayerState LastState { get; private set; } = new();

    private TaskCompletionSource<(List<PlaylistItem> items, string error)>? _playlistsTcs;
    private bool _pendingAutoPlay;
    private bool _pendingShuffle;
    private DateTime _autoPlayDeadline;
    private DateTime _lastStateAt = DateTime.MinValue;
    private string _pendingId = "";
    private readonly System.Windows.Threading.DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>Linhas de diagnóstico para o log.txt.</summary>
    public event Action<string>? Diag;

    // ---- vigia de música travada ----
    private string _lastRaw = "";
    private bool _userPaused;
    private double _progressTime = -1;
    private string _progressKey = "";
    private DateTime _progressAt = DateTime.Now;
    private int _stallStage;
    private DateTime _lastRecover = DateTime.MinValue;

    // ---- cofre do login ----
    private bool _restoredLogin;
    private DateTime _readyAt = DateTime.MaxValue;
    private DateTime _lastLoginSave = DateTime.MinValue;

    private async void KeepLogin(PlayerState st)
    {
        var core = Web.CoreWebView2;
        if (core == null || (DateTime.Now - _readyAt).TotalSeconds < 5) return; // página ainda montando
        try
        {
            if (st.LoggedIn)
            {
                if (_restoredLogin) { _restoredLogin = false; Diag?.Invoke("Login do cofre aceito pelo Google."); }
                if ((DateTime.Now - _lastLoginSave).TotalSeconds < 60) return;
                _lastLoginSave = DateTime.Now;
                await LoginKeeper.SaveAsync(core.CookieManager);
            }
            else if (_restoredLogin && st.HasPlayer)
            {
                _restoredLogin = false;
                LoginKeeper.Forget();
                Diag?.Invoke("O Google recusou o login guardado (sessão encerrada no servidor). Cofre apagado; é preciso entrar de novo.");
            }
        }
        catch (Exception ex) { Diag?.Invoke("Cofre do login: " + ex.Message); }
    }

    public PlayerWindow(WebServiceSpec spec)
    {
        _spec = spec;
        InitializeComponent();
        Title = "Dial · " + ServiceName;
        BannerText.Text = $"Entre na sua conta do {ServiceName} aqui embaixo. Depois clique em esconder: a música continua tocando e o Dial fica no ícone perto do relógio.";
        Closing += OnClosing;
        // Vigia independente da página: se a ponte travar, o "Carregando…" não fica para sempre.
        _watch.Tick += (_, _) =>
        {
            if (!_pendingAutoPlay) { _watch.Stop(); return; }
            if (DateTime.Now < _autoPlayDeadline) return;
            _pendingAutoPlay = false;
            _watch.Stop();
            var stale = (DateTime.Now - _lastStateAt).TotalSeconds;
            Diag?.Invoke($"Tempo esgotado tocando {_pendingId}: url={Web.CoreWebView2?.Source} ponte={(IsReady ? "ok" : "não carregou")} " +
                         $"último estado há {(stale > 9999 ? "nunca" : $"{stale:0}s")} login={LastState.LoggedIn} player={LastState.HasPlayer} tocando={LastState.Playing}");
            // retomada automática que falhou de novo: só registra, sem encher a tela de avisos
            if (_pendingId == "(retomar)" && _recoverCount > 1) return;
            PlayFailed?.Invoke(!IsReady || stale > 5
                ? $"O {ServiceName} não respondeu. Tente de novo (ou abra o player pelo ícone ♪)"
                : LastState.LoggedIn ? "Não consegui começar a tocar"
                : $"Sua conta saiu do {ServiceName}. Entre de novo no player");
        };
    }

    public async Task InitAsync(bool firstRun)
    {
        if (!firstRun)
        {
            // o WebView2 precisa de uma janela real para iniciar: abre fora da tela
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000;
            Top = -32000;
            ShowInTaskbar = false;
            ShowActivated = false;
        }
        Show();
        await InitWebAsync();
        if (!firstRun)
        {
            HidePlayer();
            ShowActivated = true;
        }
    }

    private async Task InitWebAsync()
    {
        await Web.EnsureCoreWebView2Async(await WebEnv.GetAsync());

        var core = Web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;

        // "Sair do site? As alterações talvez não sejam salvas": alguns sites pedem isso ao trocar de
        // playlist e a troca fica parada esperando alguém clicar. Aqui a resposta é sempre "Sair".
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.ScriptDialogOpening += (_, ev) =>
        {
            if (ev.Kind == CoreWebView2ScriptDialogKind.Beforeunload) ev.Accept();
            else if (ev.Kind == CoreWebView2ScriptDialogKind.Alert) { Diag?.Invoke("Aviso do site: " + ev.Message); ev.Accept(); }
            // confirm/prompt: responde "Cancelar" (não chamar Accept)
        };

        await core.AddScriptToExecuteOnDocumentCreatedAsync(LoadBridge());
        core.WebMessageReceived += OnWebMessage;
        // Aba do player travou ou caiu: registra e recarrega sozinho
        core.ProcessFailed += (_, ev) =>
        {
            Diag?.Invoke($"Navegador interno falhou: {ev.ProcessFailedKind} ({ev.Reason}, código {ev.ExitCode})");
            if (ev.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                or CoreWebView2ProcessFailedKind.FrameRenderProcessExited)
                Dispatcher.BeginInvoke(() => { _lastRecover = DateTime.MinValue; Recover("aba caiu"); });
        };
        core.NavigationCompleted += (_, _) =>
        {
            if (!_pendingAutoPlay) return;
            // Playlist privada/curtidas sem login: o site manda de volta para a página inicial
            if (!_pendingId.StartsWith("(") && !_spec.IsOnPlaylist(core.Source ?? "", _pendingId))
            {
                _pendingAutoPlay = false;
                Diag?.Invoke($"Playlist {_pendingId} voltou para {core.Source} (login={LastState.LoggedIn})");
                PlayFailed?.Invoke(LastState.LoggedIn
                    ? "Essa playlist não abriu"
                    : $"Sua conta saiu do {ServiceName}. Entre de novo no player");
                return;
            }
            _autoPlayDeadline = DateTime.Now.AddSeconds(12);
        };
        // Links externos (ex.: "abrir no navegador") vão para o navegador padrão
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Host.EndsWith(_spec.Host))
                core.Navigate(e.Uri);
            else
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
        };

        // Cofre do login: se o perfil abriu sem os cookies do Google, devolve a cópia salva
        if (_spec.GoogleLogin) try
        {
            var had = await LoginKeeper.DescribeAsync(core.CookieManager);
            Diag?.Invoke($"Cookies de login ao abrir: {had} (cofre: {(LoginKeeper.HasBackup ? "sim" : "não")})");
            if (had == "nenhum" && LoginKeeper.HasBackup)
            {
                var n = LoginKeeper.Restore(core.CookieManager);
                _restoredLogin = n > 0;
                Diag?.Invoke($"Login devolvido do cofre ({n} cookies)");
            }
        }
        catch (Exception ex) { Diag?.Invoke("Cofre do login: " + ex.Message); }

        core.Navigate(Home);

        // Sinal de vida: a ponte manda estado a cada 0,5 s. Se sumir com música tocando, recarrega.
        var health = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        health.Tick += (_, _) =>
        {
            if (Web.CoreWebView2 == null) { health.Stop(); return; }
            var silent = (DateTime.Now - _lastStateAt).TotalSeconds;
            if (IsReady && _everPlayed && silent > 12 && !_userPaused && LastState.Ps is 1 or 3
            && !string.IsNullOrEmpty(LastState.Title) && !_pendingAutoPlay)
                Recover($"página sem responder há {silent:0}s");
        };
        health.Start();
    }

    private string LoadBridge()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames().First(n => n.EndsWith("." + _spec.Bridge));
        using var s = asm.GetManifestResourceStream(name)!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();
            switch (type)
            {
                case "ready":
                    IsReady = true;
                    _readyAt = DateTime.Now;
                    BridgeReady?.Invoke();
                    break;
                case "state":
                    var st = new PlayerState
                    {
                        Title = Str(root, "title"),
                        Artist = Str(root, "artist"),
                        Album = Str(root, "album"),
                        Art = Str(root, "art"),
                        Playing = root.TryGetProperty("playing", out var p) && p.GetBoolean(),
                        Time = Num(root, "time"),
                        Duration = Num(root, "duration"),
                        Volume = (int)Num(root, "volume", -1),
                        LoggedIn = root.TryGetProperty("loggedIn", out var l) && l.GetBoolean(),
                        HasPlayer = root.TryGetProperty("hasPlayer", out var h) && h.GetBoolean(),
                        Ps = (int)Num(root, "ps", -9),
                        Ad = root.TryGetProperty("ad", out var ad) && ad.ValueKind == JsonValueKind.True,
                    };
                    LastState = st;
                    _lastStateAt = DateTime.Now;
                    _lastRaw = e.WebMessageAsJson;
                    HandleAutoPlay(st);
                    CheckStall(st);
                    if (_spec.GoogleLogin) KeepLogin(st);
                    PlayerStateChanged?.Invoke(st);
                    break;
                case "playlists":
                    var items = new List<PlaylistItem>();
                    foreach (var it in root.GetProperty("items").EnumerateArray())
                        items.Add(new PlaylistItem
                        {
                            Id = Str(it, "id"),
                            Title = Str(it, "title"),
                            Subtitle = Str(it, "subtitle"),
                            Thumb = Str(it, "thumb"),
                        });
                    _playlistsTcs?.TrySetResult((items, Str(root, "error")));
                    break;
            }
        }
        catch { /* mensagem malformada: ignora */ }
    }

    private void HandleAutoPlay(PlayerState st)
    {
        if (_shuffleWaiting && st.Playing && !st.Ad && !string.IsNullOrEmpty(st.Title))
            _ = ShuffleAndSkipAsync();
        if (!_pendingAutoPlay) return;
        // Sem Premium pode entrar um anúncio antes (sem título): tocando já conta como sucesso.
        var src = Web.CoreWebView2?.Source ?? "";
        // precisa já estar na playlist escolhida (durante a troca a página antiga ainda manda o estado dela)
        var onWatch = _pendingId.StartsWith("(") || _spec.IsOnPlaylist(src, _pendingId);
        if (st.Playing && onWatch && (!string.IsNullOrEmpty(st.Title) || st.Time > 0))
        {
            _pendingAutoPlay = false;
            _watch.Stop();
            Diag?.Invoke($"Playlist {_pendingId} começou: {(st.Ad ? "(anúncio primeiro)" : st.Title)}");
            if (_pendingShuffle)
            {
                _pendingShuffle = false;
                _shuffleWaiting = true; // embaralha só depois do anúncio (o botão some durante o anúncio)
            }
            return;
        }
        // o prazo e a falha ficam com o _watch
        // a página da playlist abriu: aperta o "tocar" dela (no YouTube Music a música já vem carregada)
        if (onWatch && !st.Playing && DateTime.Now < _autoPlayDeadline && (DateTime.Now - _lastStart).TotalSeconds > 2)
        {
            _lastStart = DateTime.Now;
            Exec(_pendingId.StartsWith("(") ? "__dial.play()" : "__dial.startPage()");
        }
    }

    /// <summary>
    /// Música que deveria estar tocando mas o tempo não anda: 1º tenta dar play,
    /// depois recarrega a página na mesma música/playlist.
    /// </summary>
    private void CheckStall(PlayerState st)
    {
        var now = DateTime.Now;
        var key = st.TrackKey;
        var atEnd = st.Duration > 0 && st.Time >= st.Duration - 1.5;
        // Pausa (2) é sempre intencional: botão do app, tecla de mídia do teclado ou o próprio site
        var pausedOnPurpose = st.Ps == 2 || st.Ps == 0;
        if (st.Playing && st.Ps == 1 && _progressKey == key && st.Time - _progressTime > 0.05) _everPlayed = true;
        // Ao abrir o app o site restaura a última música parada: isso não é travamento
        if (!_everPlayed || _pendingAutoPlay || _userPaused || pausedOnPurpose || string.IsNullOrEmpty(st.Title) || atEnd
            || key != _progressKey || Math.Abs(st.Time - _progressTime) > 0.05)
        {
            if (_stallStage > 0 && key == _progressKey && Math.Abs(st.Time - _progressTime) > 0.05)
                Diag?.Invoke("Voltou a tocar: " + st.Title);
            if (st.Playing && Math.Abs(st.Time - _progressTime) > 0.05) _recoverCount = 0; // tocando de verdade
            if (key != _progressKey || Math.Abs(st.Time - _progressTime) > 0.05) _stallStage = 0;
            _progressKey = key;
            _progressTime = st.Time;
            _progressAt = now;
            return;
        }
        var stuck = (now - _progressAt).TotalSeconds;
        if (stuck > 8 && _stallStage == 0)
        {
            _stallStage = 1;
            Diag?.Invoke($"Música parada há {stuck:0}s, tentando play: {_lastRaw}");
            Exec("__dial.play()");
        }
        else if (stuck > 20 && _stallStage == 1)
        {
            _stallStage = 2;
            Recover("música travada");
        }
    }

    /// <summary>Recarrega a página do player e retoma a reprodução.</summary>
    public void Recover(string why)
    {
        var core = Web.CoreWebView2;
        if (core == null) return;
        if ((DateTime.Now - _lastRecover).TotalSeconds < 15) return; // não fica em loop
        // Várias tentativas seguidas sem sucesso: dá um tempo de 3 min em vez de insistir
        if ((DateTime.Now - _lastRecover).TotalMinutes > 5) _recoverCount = 0;
        if (_recoverCount >= 3 && (DateTime.Now - _lastRecover).TotalMinutes < 3) return;
        _lastRecover = DateTime.Now;
        _recoverCount++;
        Diag?.Invoke($"Recuperando o player, tentativa {_recoverCount} ({why}): url={core.Source} último={_lastRaw}");
        _userPaused = false;
        // só manda retomar se havia música tocando; senão só recarrega
        if (_everPlayed && !string.IsNullOrEmpty(LastState.Title))
        {
            _pendingAutoPlay = true;
            _pendingShuffle = false;
            _pendingId = "(retomar)";
            _autoPlayDeadline = DateTime.Now.AddSeconds(25);
            _watch.Start();
        }
        try
        {
            // 1ª tentativa recarrega; as próximas abrem o endereço do zero
            if (_recoverCount <= 1) core.Reload();
            else core.Navigate(string.IsNullOrEmpty(core.Source) ? Home : core.Source);
        }
        catch { core.Navigate(Home); }
    }

    private int _recoverCount;
    private DateTime _lastStart = DateTime.MinValue;
    /// <summary>Já tocou música nesta sessão do app (só então o vigia de travamento age).</summary>
    private bool _everPlayed;

    /// <summary>Página sem dar sinal de vida há um tempo: comandos não chegariam a lugar nenhum.</summary>
    private bool PageDead => IsReady && (DateTime.Now - _lastStateAt).TotalSeconds > 6;

    private bool _shuffleWaiting;

    private async Task ShuffleAndSkipAsync()
    {
        _shuffleWaiting = false;
        try
        {
            var core = Web.CoreWebView2;
            if (core == null) return;
            // shuffleStart é assíncrono na página (muda, embaralha, pula, desmuta); aqui só dispara
            var found = await WithTimeout(core.ExecuteScriptAsync(
                "(() => { if (!window.__dial || !__dial.shuffleStart) return false; __dial.shuffleStart(); return true; })()"), 2000);
            if (found != "true") Diag?.Invoke("Aleatório: a página não respondeu ao embaralhar.");
        }
        catch (Exception ex) { Diag?.Invoke("Aleatório: " + ex.Message); }
    }

    /// <summary>Espera o script no máximo <paramref name="ms"/>; página travada devolve "".</summary>
    private static async Task<string> WithTimeout(Task<string> t, int ms) =>
        await Task.WhenAny(t, Task.Delay(ms)) == t ? await t : "";

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double Num(JsonElement e, string name, double def = 0) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;

    private void Exec(string js)
    {
        if (Web.CoreWebView2 == null) return;
        _ = Web.CoreWebView2.ExecuteScriptAsync($"try {{ if (window.__dial) {{ {js}; }} }} catch (e) {{}}");
    }

    // ----------------- comandos -----------------

    public void TogglePlay()
    {
        if (PageDead) { Recover("página parada (play/pausa)"); return; }
        _userPaused = LastState.Playing; // estava tocando -> agora o usuário pausou
        _stallStage = 0;
        _progressAt = DateTime.Now;
        Exec("__dial.toggle()");
    }

    public void Next()
    {
        if (PageDead) { Recover("página parada (próxima)"); return; }
        _userPaused = false;
        _progressAt = DateTime.Now;
        Exec("__dial.next()");
    }

    public void Previous()
    {
        if (PageDead) { Recover("página parada (anterior)"); return; }
        _userPaused = false;
        _progressAt = DateTime.Now;
        Exec("__dial.prev()");
    }

    public async Task<int> VolumeByAsync(int delta)
    {
        if (Web.CoreWebView2 == null) return -1;
        var r = await WithTimeout(Web.CoreWebView2.ExecuteScriptAsync($"window.__dial ? __dial.volumeBy({delta}) : -1"), 2000);
        return int.TryParse(r, out var v) ? v : -1;
    }

    public void PlayPlaylist(string playlistId, bool shuffle)
    {
        if (Web.CoreWebView2 == null) return;
        _pendingAutoPlay = true;
        _pendingShuffle = shuffle;
        _pendingId = playlistId;
        _userPaused = false;
        _shuffleWaiting = false;
        _autoPlayDeadline = DateTime.Now.AddSeconds(20);
        _watch.Start();
        Diag?.Invoke($"Tocar playlist {playlistId} (ponte={(IsReady ? "ok" : "não carregou")}, login={LastState.LoggedIn})");
        Web.CoreWebView2.Navigate(_spec.PlaylistUrl(playlistId));
    }

    public async Task<(List<PlaylistItem> items, string error)> GetPlaylistsAsync()
    {
        if (Web.CoreWebView2 == null || !IsReady) return (new(), "player ainda carregando");
        _playlistsTcs = new TaskCompletionSource<(List<PlaylistItem>, string)>();
        Exec("__dial.getPlaylists()");
        var done = await Task.WhenAny(_playlistsTcs.Task, Task.Delay(15000));
        return done == _playlistsTcs.Task ? _playlistsTcs.Task.Result : (new(), "tempo esgotado");
    }

    public void SetBanner(string text) => BannerText.Text = text;

    // ----------------- janela -----------------

    public void ShowPlayer()
    {
        Native.SetToolWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle, false);
        ShowInTaskbar = true;
        if (!IsVisible) Show();
        if (Left < -10000)
        {
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
            Top = SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height - Height) / 2;
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => HidePlayer();

    /// <summary>
    /// "Esconde" o player jogando a janela para fora da tela. Com Hide() o WebView2 vira página
    /// em segundo plano e o site pode travar na troca de música.
    /// </summary>
    public void HidePlayer()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ShowInTaskbar = false;
        Left = -32000;
        Top = -32000;
        Native.SetToolWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle, true);
    }

    /// <summary>
    /// Fecha o navegador interno com calma, para ele gravar os cookies (o login) no disco.
    /// </summary>
    public async Task ShutdownAsync()
    {
        var core = Web.CoreWebView2;
        if (core == null) return;
        var exited = new TaskCompletionSource();
        core.Environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
        try
        {
            if (_spec.GoogleLogin)
            {
                if (LastState.LoggedIn) await LoginKeeper.SaveAsync(core.CookieManager);
                Diag?.Invoke($"Saindo. Cookies de login: {await LoginKeeper.DescribeAsync(core.CookieManager)}");
            }
        }
        catch { }
        // página travada (ex.: diálogo aberto) não pode segurar a saída
        try { await WithTimeout(core.ExecuteScriptAsync("try { window.__dial && __dial.pause && __dial.pause(); } catch (e) {}"), 1500); } catch { }
        Web.Dispose();
        await Task.WhenAny(exited.Task, Task.Delay(4000));
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (AllowClose) return;
        e.Cancel = true; // fechar = esconder; a rádio continua tocando
        HidePlayer();
    }
}
