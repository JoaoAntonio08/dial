using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace Dial;

public partial class App : Application
{
    private Mutex? _single;
    private Settings _settings = new();
    private IMusicSource _source = null!;
    private string ServiceName => _source.Service.Name;
    private bool IsYouTube => _source.Service.Id == ServiceId.YouTubeMusic;
    private OverlayWindow _overlay = null!;
    private HotkeyManager _hotkeys = null!;
    private ControllerPoller? _pad;
    private TrayIcon _tray = null!;
    private readonly CoverArt _covers = new();

    private List<PlaylistItem> _library = new();
    private bool _loadingPlaylists;
    private bool _playlistsFetched;
    private string _playlistError = "";
    private string _lastTrackKey = "";
    private string _currentPlaylistId = "";
    private bool _warnedLogin;
    private bool _wasLoggedIn;
    private bool _exiting;

    // estado do menu da rádio
    private List<MenuEntry> _entries = new();
    private int _menuIndex;
    private string _lastMenuId = "";
    private int _openCount;
    private readonly DispatcherTimer _pushDebounce = new() { Interval = TimeSpan.FromMilliseconds(120) };

    // o YouTube Music mantém o nome antigo do arquivo (quem atualizou não perde o cache)
    private string PlaylistCache => Path.Combine(Settings.Folder,
        IsYouTube ? "playlists.json" : $"playlists-{_source.Service.Id.ToString().ToLowerInvariant()}.json");
    private bool MenuOpen => _overlay?.MenuVisible == true;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // "--restart": aberto pelo próprio Dial ao trocar de serviço; espera a instância antiga sair
        _single = new Mutex(false, "Dial.SingleInstance");
        bool first;
        try { first = _single.WaitOne(e.Args.Contains("--restart") ? 20000 : 0); }
        catch (AbandonedMutexException) { first = true; }
        if (!first)
        {
            _single = null;
            MessageBox.Show("O Dial já está rodando. Procure o ícone ♪ perto do relógio.", "Dial");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            Log("Erro: " + ex.Exception);
        };

        _settings = Settings.Load();
        // atalho no Menu Iniciar: é o que faz o Dial aparecer na busca do Windows
        var shortcut = StartMenu.Ensure();
        if (_settings.UiVersion < 2)
        {
            // visual novo: rádio no topo, centralizada
            _settings.UiVersion = 2;
            _settings.OverlayPosition = "TopCenter";
            _settings.Save();
        }
        // Primeira vez: pergunta de onde vem a música
        if (!Services.TryParse(_settings.Service, out var serviceId))
        {
            var pick = new SetupWindow(_settings);
            pick.ShowDialog();
            if (pick.Chosen == null) { Shutdown(); return; }
            serviceId = pick.Chosen.Value;
            _settings.Service = serviceId.ToString();
            _settings.FirstRun = true;
            _settings.Save();
        }
        _source = serviceId is ServiceId.Spotify or ServiceId.AppleMusic
            ? new SystemMediaSource(serviceId, _settings)
            : new PlayerWindow(WebServiceSpec.For(serviceId));

        Log($"Dial iniciado com {ServiceName} ({Environment.ProcessPath}, build {File.GetLastWriteTime(Environment.ProcessPath ?? ""):yyyy-MM-dd HH:mm}).");
        if (shortcut.Length > 0) Log(shortcut);
        LoadPlaylistCache();
        // Mesmo com o menu fechado: a página já pinta os cards escondida, e abrir fica instantâneo
        _pushDebounce.Tick += (_, _) => { _pushDebounce.Stop(); PushMenu(rebuild: true); };

        _overlay = new OverlayWindow();
        _overlay.ApplyPosition(_settings.OverlayPosition);

        _hotkeys = new HotkeyManager { IsMenuOpen = () => MenuOpen };
        _hotkeys.Command += OnCommand;
        _hotkeys.Load(_settings.Keys);

        StartController();

        _tray = new TrayIcon(_source.Service, _source.OpenLabel);
        _tray.Command += OnCommand;
        _tray.OpenMenu += () => OnCommand(RadioCommand.Menu);
        _tray.OpenPlayer += () => _source.ShowPlayer();
        _tray.ChangeService += ChangeService;
        _tray.ConnectSpotify += ConnectSpotify;
        _tray.ReloadPlaylists += () => _ = RefreshPlaylistsAsync(force: true);
        _tray.EditSettings += EditSettings;
        _tray.ReloadSettings += ReloadSettings;
        _tray.SteamModeChanged += SetSteamMode;
        _tray.SteamHelp += ShowSteamHelp;
        _tray.Exit += ExitApp;
        _tray.SetSteamChecked(_settings.UseSteamInput);
        _tray.SetSpotifyConnected(_source.HasLibrary);

        _source.PlayerStateChanged += OnState;
        _source.PlayFailed += OnPlayFailed;
        _source.Diag += Log;
        var bridgeSeen = false;
        _source.BridgeReady += () =>
        {
            if (!bridgeSeen) { bridgeSeen = true; Log($"{ServiceName} conectado (login={_source.LastState.LoggedIn})."); }
            if (MenuOpen) PushMenu(rebuild: true);
            if (!_playlistsFetched) _ = RefreshPlaylistsAsync(force: false);
        };

        var firstRun = _settings.FirstRun;
        try
        {
            await _source.InitAsync(firstRun);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Não consegui iniciar o navegador interno (WebView2).\n\n" +
                "Instale o \"Microsoft Edge WebView2 Runtime\" pelo site da Microsoft e abra o Dial de novo.\n\n" + ex.Message,
                "Dial", MessageBoxButton.OK, MessageBoxImage.Error);
            ExitApp();
            return;
        }

        if (firstRun)
        {
            _settings.FirstRun = false;
            _settings.Save();
        }

        // pré-aquece o menu com as playlists do cache (capas + texturas) antes da primeira abertura
        _ = _covers.LoadMissingAsync(_library.Select(x => x.Thumb), () => _pushDebounce.Start());
        _pushDebounce.Start();

        if (_hotkeys.Failures.Count > 0) Log("Atalhos em uso por outro programa: " + string.Join(", ", _hotkeys.Failures));
        var failures = _hotkeys.Failures.Count > 0
            ? "\nAtalhos que não funcionaram: " + string.Join(", ", _hotkeys.Failures)
            : "";
        _tray.Notify("Dial está rodando", $"{ServiceName}. " + OpenHint() + failures);
    }

    // ------------------------------------------------------------------ serviço

    /// <summary>Escolhe outro serviço e reabre o Dial com ele.</summary>
    private void ChangeService()
    {
        var pick = new SetupWindow(_settings, current: _source.Service.Id);
        pick.ShowDialog();
        if (pick.Chosen == null) return;
        if (pick.Chosen == _source.Service.Id)
        {
            if (pick.SpotifyChanged) AfterSpotifyChange();
            return;
        }
        _settings.Service = pick.Chosen.Value.ToString();
        _settings.FirstRun = true;
        _settings.Save();
        Log($"Trocando de {ServiceName} para {Services.Get(pick.Chosen.Value).Name}.");
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--restart") { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log("Reabrir: " + ex.Message);
            _tray.Notify("Feche e abra o Dial", $"A troca para {Services.Get(pick.Chosen.Value).Name} vale na próxima abertura.");
            return;
        }
        ExitApp();
    }

    private void ConnectSpotify()
    {
        var w = new SetupWindow(_settings, spotifyOnly: true);
        w.ShowDialog();
        if (w.SpotifyChanged) AfterSpotifyChange();
    }

    private void AfterSpotifyChange()
    {
        (_source as SystemMediaSource)?.Spotify?.Reload();
        _library = new();
        _playlistsFetched = false;
        _playlistError = "";
        SavePlaylistCache();
        _tray.SetSpotifyConnected(_source.HasLibrary);
        PushMenu(rebuild: true);
        if (_source.HasLibrary) _ = RefreshPlaylistsAsync(force: true);
    }

    // ------------------------------------------------------------------ entrada

    private string OpenHint() => _settings.UseSteamInput
        ? "Abrir a rádio: segure Back + ↑ no controle (Steam Input) ou NumPad0 / Ctrl+Alt+M."
        : _settings.UseXInput
            ? $"Abrir a rádio: segure {ControllerPoller.Describe(_settings.ControllerModifier)} + ↑ no controle ou NumPad0 / Ctrl+Alt+M."
            : "Abrir a rádio: NumPad0 ou Ctrl+Alt+M.";

    private void StartController()
    {
        _pad?.Dispose();
        _pad = null;
        // No modo Steam Input quem lê o controle é o Steam (vira tecla do NumPad); o app não lê nada.
        if (!_settings.UseXInput) return;
        _pad = new ControllerPoller(_settings.ControllerModifier) { IsMenuOpen = () => MenuOpen };
        _pad.Command += OnCommand;
        _pad.Start();
    }

    private void SetSteamMode(bool on)
    {
        _settings.ControllerMode = on ? "Steam" : "XInput";
        _settings.Save();
        StartController();
        if (MenuOpen) PushMenu(rebuild: false);
        _tray.Notify(on ? "Modo Steam Input ligado" : "Modo XInput ligado",
            on ? "O app parou de ler o controle direto. Configure o Steam Input (ícone ♪ → Como configurar o Steam Input…)."
               : "O app lê o controle direto. Atenção: o jogo também recebe os botões.");
    }

    private void ShowSteamHelp()
    {
        MessageBox.Show(
            "Com o Steam Input, segurar o botão Back faz o Steam trocar os botões do controle por teclas do NumPad.\n" +
            "O jogo não recebe nada enquanto você segura Back, então o direcional não faz a função dele no jogo.\n\n" +
            "1) Steam → Biblioteca → o seu jogo → ícone do controle (Configuração do controle).\n" +
            "   Se pedir, ative o Steam Input para este jogo (Propriedades → Controle).\n" +
            "2) Clique no ícone de engrenagem/“Conjuntos de ações” → Adicionar CAMADA de ação → nome: Rádio.\n" +
            "3) Dentro da camada Rádio, defina (tipo: Tecla do teclado):\n" +
            "      D-pad ↑ = NumPad 8      D-pad ↓ = NumPad 2\n" +
            "      D-pad ← = NumPad 4      D-pad → = NumPad 6\n" +
            "      A = NumPad 5            B = NumPad 0\n" +
            "      RB = NumPad +           LB = NumPad -\n" +
            "4) Volte ao conjunto padrão, clique no botão Back/View (Select/Share no PlayStation) →\n" +
            "   escolha “Manter camada de ação” → Rádio.\n" +
            "5) Aqui no ícone ♪, marque “Controle pelo Steam Input”.\n\n" +
            "Pronto: Back+↑ abre/fecha a rádio · Back+←/→ troca de card (ou de música) ·\n" +
            "Back+A toca · Back+B fecha · Back+↓ play/pause · Back+RB/LB volume.\n\n" +
            "O Back sozinho deixa de fazer a função dele no jogo. Se precisar dela, use outro botão para a camada (ex.: L3).",
            "Dial — Steam Input", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void OnCommand(RadioCommand cmd)
    {
        try
        {
            switch (cmd)
            {
                case RadioCommand.TogglePlay:
                    _source.TogglePlay();
                    var st = Clone(_source.LastState);
                    st.Playing = !st.Playing;
                    _overlay.ShowCard(st, _settings.CardSeconds, st.Playing ? "▶ Tocando" : "❚❚ Pausado");
                    break;
                case RadioCommand.Next:
                    _source.Next();
                    _overlay.ShowCard(_source.LastState, _settings.CardSeconds, "⏭ Próxima");
                    break;
                case RadioCommand.Previous:
                    _source.Previous();
                    _overlay.ShowCard(_source.LastState, _settings.CardSeconds, "⏮ Anterior");
                    break;
                case RadioCommand.VolumeUp:
                case RadioCommand.VolumeDown:
                    var step = Math.Clamp(_settings.VolumeStep, 1, 50) * (cmd == RadioCommand.VolumeUp ? 1 : -1);
                    var v = await _source.VolumeByAsync(step);
                    if (MenuOpen) { if (v >= 0) _overlay.SetVolume(v); break; }
                    _overlay.ShowCard(_source.LastState, _settings.CardSeconds, v >= 0 ? $"🔊 Volume {v}%" : "🔊 Volume");
                    break;
                case RadioCommand.Menu:
                    if (MenuOpen) CloseMenu(); else OpenMenu();
                    break;
                case RadioCommand.MenuUp:
                    MoveMenu(-1);
                    break;
                case RadioCommand.MenuDown:
                    MoveMenu(+1);
                    break;
                case RadioCommand.MenuSelect:
                    if (MenuOpen && _menuIndex >= 0 && _menuIndex < _entries.Count) _entries[_menuIndex].OnSelect?.Invoke();
                    break;
                case RadioCommand.MenuBack:
                    if (MenuOpen) CloseMenu();
                    break;
            }
        }
        catch (Exception ex) { Log("Comando " + cmd + ": " + ex.Message); }
    }

    private static PlayerState Clone(PlayerState s) => JsonSerializer.Deserialize<PlayerState>(JsonSerializer.Serialize(s))!;

    // ------------------------------------------------------------------ menu da rádio

    private void OpenMenu()
    {
        _openCount++;
        PushMenu(rebuild: true, keepId: string.IsNullOrEmpty(_lastMenuId) ? _currentPlaylistId : _lastMenuId);
        _overlay.ShowMenu(BuildView());
        _hotkeys.SetMenuMode(true);

        if (_library.Count == 0 && !_loadingPlaylists && _source.HasLibrary && _source.LastState.LoggedIn) _ = RefreshPlaylistsAsync(force: true);
        _ = _covers.LoadMissingAsync(_entries.Select(x => x.Thumb), () => _pushDebounce.Start());
    }

    private void CloseMenu()
    {
        if (_menuIndex >= 0 && _menuIndex < _entries.Count) _lastMenuId = _entries[_menuIndex].Id;
        _overlay.HideMenu();
        _hotkeys.SetMenuMode(false);
    }

    private void MoveMenu(int delta)
    {
        if (!MenuOpen || _entries.Count == 0) return;
        _menuIndex = (_menuIndex + delta + _entries.Count) % _entries.Count;
        PushMenu(rebuild: false, moved: delta);
    }

    /// <summary>Monta (se preciso) a lista de quadrados e atualiza o menu na tela.</summary>
    private void PushMenu(bool rebuild, string? keepId = null, int moved = 0)
    {
        if (rebuild)
        {
            var currentId = keepId ?? (_menuIndex >= 0 && _menuIndex < _entries.Count ? _entries[_menuIndex].Id : "");
            _entries = BuildEntries();
            var idx = _entries.FindIndex(x => x.Id == currentId);
            _menuIndex = idx >= 0 ? idx : 0;
        }
        if (MenuOpen) _overlay.UpdateMenu(BuildView(), moved);
    }

    private MenuView BuildView()
    {
        var st = _source.LastState;
        var status = !_source.IsReady ? $"Conectando ao {ServiceName}…"
            : !_source.Service.Embedded && !st.HasPlayer ? $"O {ServiceName} não está aberto. Escolha “{_source.OpenLabel}” ou dê play."
            : _loadingPlaylists ? "Carregando suas playlists…"
            : st.HasPlayer && !st.LoggedIn ? $"Sua conta não está conectada ao {ServiceName}. Escolha “{_source.OpenLabel}” e entre de novo."
            : _library.Count == 0 && !string.IsNullOrEmpty(_playlistError) ? "Não consegui ler suas playlists (" + _playlistError + ")."
            : "";

        var hasTrack = !string.IsNullOrEmpty(st.Title) && !st.Ad;
        return new MenuView
        {
            Items = _entries.Select(x => new MenuTile
            {
                Id = x.Id,
                Kind = x.Kind,
                Title = x.Title,
                Subtitle = x.Subtitle,
                Cover = _covers.Get(x.Thumb)?.Data ?? "",
                Playing = x.Playing,
                On = x.On,
            }).ToList(),
            Index = _menuIndex,
            NowTitle = hasTrack ? st.Title : "",
            NowArtist = hasTrack ? st.Artist : "",
            Status = status,
            Volume = st.Volume,
            PadGlyphs = _settings.UseXInput || _settings.UseSteamInput,
        };
    }

    /// <summary>"RÁDIO · nome da playlist" no aviso de música nova.</summary>
    private string CardLabel()
    {
        var name = _entries.FirstOrDefault(x => x.Id == _currentPlaylistId)?.Title
                   ?? _library.FirstOrDefault(x => x.Id == _currentPlaylistId)?.Title;
        return string.IsNullOrEmpty(name) ? "Rádio" : "Rádio  ·  " + name;
    }

    private List<MenuEntry> BuildEntries()
    {
        var list = new List<MenuEntry>();
        var st = _source.LastState;
        var loggedOut = st.HasPlayer && !st.LoggedIn;

        var playerCard = new MenuEntry
        {
            Id = "::player",
            Kind = "player",
            Title = _source.OpenLabel,
            Subtitle = _source.Service.Embedded ? "Login, busca e fila completa" : "Busca, fila e conta",
            OnSelect = () => { CloseMenu(); _source.ShowPlayer(); },
        };
        if (loggedOut) list.Add(playerCard);

        // Sem biblioteca (Apple Music, ou Spotify sem a Web API): só o atalho para o app
        if (!_source.HasLibrary)
        {
            list.Add(playerCard);
            return list;
        }

        if (IsYouTube)
            foreach (var x in _settings.ExtraPlaylists)
            {
                var id = ExtractListId(x.Url);
                if (string.IsNullOrEmpty(id)) continue;
                list.Add(PlaylistEntry(new PlaylistItem { Id = id, Title = string.IsNullOrWhiteSpace(x.Name) ? id : x.Name, Subtitle = "Fixada" }));
            }

        var lib = _library.ToList();
        foreach (var b in _source.BuiltInPlaylists.Reverse())
            if (!lib.Any(p => p.Id == b.Id)) lib.Insert(0, b);
        foreach (var p in lib) list.Add(PlaylistEntry(p));

        list.Add(new MenuEntry
        {
            Id = "::shuffle",
            Kind = "shuffle",
            Title = "Aleatório",
            Subtitle = "Embaralha ao escolher a playlist",
            On = _settings.Shuffle,
            OnSelect = () =>
            {
                _settings.Shuffle = !_settings.Shuffle;
                _settings.Save();
                PushMenu(rebuild: true);
            },
        });
        if (!loggedOut) list.Add(playerCard);
        return list;
    }

    private MenuEntry PlaylistEntry(PlaylistItem p) => new()
    {
        Id = p.Id,
        Kind = "playlist",
        Title = p.Title,
        Subtitle = p.Subtitle,
        Thumb = p.Thumb,
        Playing = p.Id == _currentPlaylistId,
        OnSelect = () =>
        {
            _currentPlaylistId = p.Id;
            _source.PlayPlaylist(p.Id, _settings.Shuffle);
            CloseMenu();
            _overlay.SetCardLabel(CardLabel());
            _overlay.ShowCard(_source.LastState, _settings.CardSeconds + 2, "Carregando…");
        },
    };

    private static string ExtractListId(string urlOrId)
    {
        if (string.IsNullOrWhiteSpace(urlOrId)) return "";
        var s = urlOrId.Trim();
        var i = s.IndexOf("list=", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return s.Contains('/') ? "" : s;
        var id = s[(i + 5)..];
        var amp = id.IndexOf('&');
        return amp >= 0 ? id[..amp] : id;
    }

    private async Task RefreshPlaylistsAsync(bool force)
    {
        if (_loadingPlaylists) return;
        if (!force && _playlistsFetched) return;
        if (!_source.HasLibrary) return;
        _loadingPlaylists = true;
        if (MenuOpen) PushMenu(rebuild: false);
        try
        {
            // espera a página terminar de montar
            for (var i = 0; i < 10 && !_source.IsReady; i++) await Task.Delay(500);
            await Task.Delay(1500);
            var (items, error) = await _source.GetPlaylistsAsync();
            _playlistError = error;
            if (items.Count > 0)
            {
                _library = items;
                _playlistsFetched = true;
                SavePlaylistCache();
                _ = _covers.LoadMissingAsync(items.Select(x => x.Thumb), () => _pushDebounce.Start());
            }
            Log($"Playlists: {items.Count} encontradas" + (string.IsNullOrEmpty(error) ? "" : " — " + error));
        }
        finally
        {
            _loadingPlaylists = false;
        }
        _pushDebounce.Start();
    }

    private void LoadPlaylistCache()
    {
        try
        {
            if (File.Exists(PlaylistCache))
                _library = JsonSerializer.Deserialize<List<PlaylistItem>>(File.ReadAllText(PlaylistCache)) ?? new();
        }
        catch { _library = new(); }
    }

    private void SavePlaylistCache()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(PlaylistCache, JsonSerializer.Serialize(_library));
        }
        catch { }
    }

    // ------------------------------------------------------------------ estado

    private void OnState(PlayerState st)
    {
        if (st.Ad)
        {
            // anúncio: não mostra como música nova
        }
        else if (!string.IsNullOrEmpty(st.Title) && st.TrackKey != _lastTrackKey && MenuOpen)
        {
            // menu aberto: atualiza o "tocando" dele em vez de abrir o aviso
            _lastTrackKey = st.TrackKey;
            PushMenu(rebuild: false);
            _tray.SetTooltip($"Dial — {st.Title} · {st.Artist}");
        }
        else if (!string.IsNullOrEmpty(st.Title) && st.TrackKey != _lastTrackKey)
        {
            _lastTrackKey = st.TrackKey;
            _overlay.SetCardLabel(CardLabel());
            _overlay.ShowCard(st, _settings.CardSeconds);
            _tray.SetTooltip($"Dial — {st.Title} · {st.Artist}");
        }
        else if (_overlay.CardVisible)
        {
            _overlay.UpdateCard(st);
        }

        if (st.LoggedIn) _wasLoggedIn = true;

        if (st.HasPlayer && !st.LoggedIn && !_warnedLogin)
        {
            _warnedLogin = true;
            Log("Player sem login (conta desconectada).");
            _source.SetBanner($"Sua conta não está conectada. {_source.LoginHint} Depois clique em esconder: a música continua no ícone ♪ perto do relógio.");
            _source.ShowPlayer();
            if (_wasLoggedIn || _library.Count > 0)
                _tray.Notify($"Sua conta do {ServiceName} saiu", "A conta foi desconectada dentro do Dial. Entre de novo no player que abriu.");
            if (MenuOpen) PushMenu(rebuild: true);
        }
        else if (st.LoggedIn && _warnedLogin)
        {
            _warnedLogin = false;
            _source.SetBanner("Pronto, conta conectada. Pode clicar em esconder. " + OpenHint());
            _ = RefreshPlaylistsAsync(force: true);
        }
    }

    private void OnPlayFailed(string why)
    {
        Log("Falha ao tocar: " + why);
        _currentPlaylistId = "";
        _overlay.ShowCard(_source.LastState, _settings.CardSeconds + 3, "⚠ " + why);
        if (!_source.LastState.LoggedIn) _source.ShowPlayer();
    }

    // ------------------------------------------------------------------ configurações

    private void EditSettings()
    {
        _settings.Save();
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Settings.FilePath}\"") { UseShellExecute = true }); }
        catch { }
        _tray.Notify("Editar configurações",
            "Depois de salvar o arquivo, clique em “Aplicar configurações editadas” no ícone ♪.");
    }

    private void ReloadSettings()
    {
        _settings = Settings.Load();
        _settings.FirstRun = false;
        (_source as SystemMediaSource)?.Spotify?.Reload();
        _overlay.ApplyPosition(_settings.OverlayPosition);
        _hotkeys.Load(_settings.Keys);
        StartController();
        _tray.SetSteamChecked(_settings.UseSteamInput);
        var fail = _hotkeys.Failures.Count > 0 ? "Não funcionaram: " + string.Join(", ", _hotkeys.Failures) : "Todos os atalhos ativos.";
        _tray.Notify("Configurações aplicadas", fail);
    }

    private static void Log(string text)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}\n";
        // Arquivo aberto em modo compartilhado (um editor/antivírus segurando o log não derruba a escrita);
        // se mesmo assim falhar, vai para uma cópia em %TEMP%.
        foreach (var path in new[] { Path.Combine(Settings.Folder, "log.txt"), Path.Combine(Path.GetTempPath(), "Dial-log.txt") })
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                var bytes = System.Text.Encoding.UTF8.GetBytes(line);
                fs.Write(bytes, 0, bytes.Length);
                return;
            }
            catch { }
        }
    }

    private async void ExitApp() => await ExitAppAsync();

    private async Task ExitAppAsync()
    {
        if (_exiting) return;
        _exiting = true;
        try
        {
            _hotkeys?.Dispose();
            _pad?.Dispose();
            _tray?.Dispose();
            // fecha o navegador do player com calma para o login ficar salvo
            if (_source != null)
            {
                await _source.ShutdownAsync();
                if (_source is PlayerWindow web)
                {
                    web.AllowClose = true;
                    web.Close();
                }
            }
            _overlay?.Close();
        }
        catch (Exception ex) { Log("Sair: " + ex.Message); }
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows desligando: sem esperar, o WPF encerra o processo antes do navegador gravar o login.
        // Segura até 4 s rodando a fila de mensagens enquanto a saída limpa termina.
        Log("Windows encerrando a sessão: salvando e fechando.");
        var frame = new DispatcherFrame();
        var task = ExitAppAsync();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        task.ContinueWith(_ => Dispatcher.BeginInvoke(() => frame.Continue = false));
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        timer.Stop();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _single?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
