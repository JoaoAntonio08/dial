using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Dial;

/// <summary>
/// Spotify e Apple Music não tocam dentro de um navegador embutido (proteção de conteúdo), então o Dial
/// usa o app oficial instalado no PC e conversa com ele pelos controles de mídia do Windows: o mesmo
/// caminho das teclas de mídia do teclado. O volume é o do app no mixer do Windows.
/// </summary>
public sealed class SystemMediaSource : IMusicSource
{
    private const string AppleMusicPackage = "AppleInc.AppleMusicWin_nzyj5cx40ttypa";

    private readonly string[] _appIds;     // pedaços do identificador do app nos controles de mídia
    private readonly string[] _processes;  // nomes de processo, para achar o volume no mixer
    private readonly SpotifyApi? _spotify;
    private GlobalSystemMediaTransportControlsSessionManager? _mgr;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private string _metaKey = "";
    private string _title = "", _artist = "", _album = "", _art = "";
    private bool _fetching;
    private DateTime _lastMeta = DateTime.MinValue;
    private int _volume = -1;
    private DateTime _volumeAt = DateTime.MinValue;
    private bool _playWhenOpen;
    private DateTime _playDeadline;
    private bool _sawApp;

    public SystemMediaSource(ServiceId id, Settings settings)
    {
        Service = Services.Get(id);
        if (id == ServiceId.Spotify)
        {
            _appIds = new[] { "spotify" };
            _processes = new[] { "Spotify" };
            _spotify = new SpotifyApi(settings);
        }
        else
        {
            _appIds = new[] { "applemusic", "itunes" };
            _processes = new[] { "AppleMusic", "iTunes" };
        }
    }

    public ServiceInfo Service { get; }
    public SpotifyApi? Spotify => _spotify;
    public bool IsReady { get; private set; }
    public PlayerState LastState { get; private set; } = new() { LoggedIn = true };
    public bool HasLibrary => _spotify?.IsConnected == true;
    public string OpenLabel => "Abrir o " + Service.Name;
    public IReadOnlyList<PlaylistItem> BuiltInPlaylists => Array.Empty<PlaylistItem>();
    public string LoginHint => $"Abra o app do {Service.Name} e entre na sua conta.";

    public event Action<PlayerState>? PlayerStateChanged;
    public event Action? BridgeReady;
    public event Action<string>? PlayFailed;
    public event Action<string>? Diag;

    public async Task InitAsync(bool firstRun)
    {
        try
        {
            _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        }
        catch (Exception ex)
        {
            Diag?.Invoke("Controles de mídia do Windows indisponíveis: " + ex.Message);
        }
        _poll.Tick += (_, _) => Poll();
        _poll.Start();
        IsReady = true;
        Diag?.Invoke($"{Service.Name} pelos controles de mídia do Windows (app aberto: {(FindSession() != null ? "sim" : "não")}).");
        BridgeReady?.Invoke();
        if (firstRun && FindSession() == null) OpenApp();
    }

    private GlobalSystemMediaTransportControlsSession? FindSession()
    {
        if (_mgr == null) return null;
        try
        {
            foreach (var s in _mgr.GetSessions())
            {
                var id = s.SourceAppUserModelId ?? "";
                if (_appIds.Any(a => id.Contains(a, StringComparison.OrdinalIgnoreCase))) return s;
            }
        }
        catch { }
        return null;
    }

    private void Poll()
    {
        var s = FindSession();
        if (s == null)
        {
            if (_sawApp) { _sawApp = false; Diag?.Invoke($"{Service.Name} fechado."); }
            LastState = new PlayerState { LoggedIn = true, HasPlayer = false, Ps = -1, Volume = _volume };
            PlayerStateChanged?.Invoke(LastState);
            return;
        }
        if (!_sawApp) { _sawApp = true; Diag?.Invoke($"{Service.Name} encontrado: {s.SourceAppUserModelId}"); }

        try
        {
            var pb = s.GetPlaybackInfo();
            var status = pb.PlaybackStatus;
            var playing = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            if (_playWhenOpen)
            {
                if (DateTime.Now > _playDeadline) _playWhenOpen = false;
                else if (!playing && pb.Controls.IsPlayEnabled) { _playWhenOpen = false; _ = s.TryPlayAsync(); }
                else if (playing) _playWhenOpen = false;
            }

            var tl = s.GetTimelineProperties();
            var pos = tl.Position.TotalSeconds;
            var dur = (tl.EndTime - tl.StartTime).TotalSeconds;
            if (playing)
            {
                // o app atualiza a posição de tempos em tempos; no meio do caminho, anda junto com o relógio
                var since = (DateTimeOffset.Now - tl.LastUpdatedTime).TotalSeconds;
                if (since > 0 && since < 3600) pos += since;
            }
            if (dur > 0) pos = Math.Min(pos, dur);

            if (!_fetching && (DateTime.Now - _lastMeta).TotalSeconds > 1) _ = ReadMetaAsync(s);
            if ((DateTime.Now - _volumeAt).TotalSeconds > 3) { _volumeAt = DateTime.Now; _volume = AdjustVolume(0); }

            var ad = Service.Id == ServiceId.Spotify
                     && (_title.Equals("Advertisement", StringComparison.OrdinalIgnoreCase)
                         || (_artist.Length == 0 && _title.Equals("Spotify", StringComparison.OrdinalIgnoreCase)));

            LastState = new PlayerState
            {
                Title = _title,
                Artist = _artist,
                Album = _album,
                Art = _art,
                Playing = playing,
                Time = Math.Max(0, pos),
                Duration = Math.Max(0, dur),
                Volume = _volume,
                LoggedIn = true,
                HasPlayer = true,
                Ps = status switch
                {
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => 1,
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => 2,
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => 0,
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => 3,
                    _ => -1,
                },
                Ad = ad,
            };
            PlayerStateChanged?.Invoke(LastState);
        }
        catch (Exception ex) { Diag?.Invoke("Leitura dos controles de mídia: " + ex.Message); }
    }

    private async Task ReadMetaAsync(GlobalSystemMediaTransportControlsSession s)
    {
        _fetching = true;
        try
        {
            var p = await s.TryGetMediaPropertiesAsync();
            if (p == null) return;
            var key = (p.Title ?? "") + "\u0001" + (p.Artist ?? "");
            if (key != _metaKey)
            {
                _metaKey = key;
                _title = p.Title ?? "";
                _artist = p.Artist ?? "";
                _album = p.AlbumTitle ?? "";
                _art = "";
            }
            // a capa às vezes chega depois do nome
            if (_art.Length == 0 && p.Thumbnail != null) _art = await ThumbAsync(p.Thumbnail);
        }
        catch { }
        finally
        {
            _fetching = false;
            _lastMeta = DateTime.Now;
        }
    }

    private static async Task<string> ThumbAsync(IRandomAccessStreamReference reference)
    {
        try
        {
            using var ras = await reference.OpenReadAsync();
            using var stream = ras.AsStreamForRead();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            return ms.Length == 0 ? "" : "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch { return ""; }
    }

    /// <summary>Mexe no volume do app no mixer do Windows (delta 0 só lê). Devolve 0–100, ou -1 se o app não tem som aberto.</summary>
    private int AdjustVolume(int delta)
    {
        var result = -1;
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (dev)
                {
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                    {
                        var ss = sessions[i];
                        string name;
                        try { name = Process.GetProcessById((int)ss.GetProcessID).ProcessName; }
                        catch { continue; }
                        if (!_processes.Any(p => name.Equals(p, StringComparison.OrdinalIgnoreCase))) continue;
                        var sv = ss.SimpleAudioVolume;
                        if (delta != 0) sv.Volume = Math.Clamp(sv.Volume + delta / 100f, 0f, 1f);
                        result = (int)Math.Round(sv.Volume * 100);
                    }
                }
            }
        }
        catch (Exception ex) { Diag?.Invoke("Volume do app: " + ex.Message); }
        return result;
    }

    // ----------------- comandos -----------------

    public void TogglePlay()
    {
        var s = FindSession();
        if (s == null)
        {
            OpenApp();
            _playWhenOpen = true;
            _playDeadline = DateTime.Now.AddSeconds(25);
            return;
        }
        _ = s.TryTogglePlayPauseAsync();
    }

    public void Next() { var s = FindSession(); if (s != null) _ = s.TrySkipNextAsync(); }

    public void Previous() { var s = FindSession(); if (s != null) _ = s.TrySkipPreviousAsync(); }

    public Task<int> VolumeByAsync(int delta)
    {
        var v = AdjustVolume(delta);
        if (v >= 0) { _volume = v; _volumeAt = DateTime.Now; }
        return Task.FromResult(v);
    }

    public async void PlayPlaylist(string id, bool shuffle)
    {
        if (_spotify == null) return;
        try
        {
            if (FindSession() == null)
            {
                OpenApp();
                for (var i = 0; i < 30 && FindSession() == null; i++) await Task.Delay(500);
                await Task.Delay(1500); // o app ainda precisa se registrar como aparelho no Spotify
            }
            var r = await _spotify.PlayAsync(id, shuffle);
            Diag?.Invoke($"Spotify: tocar {id} -> {r} {_spotify.LastError}");
            switch (r)
            {
                case SpotifyPlayResult.Ok:
                    break;
                case SpotifyPlayResult.NeedsPremium:
                    OpenUri("spotify:playlist:" + id);
                    PlayFailed?.Invoke("Abri a playlist no Spotify. Tocar direto pelo Dial pede o Premium");
                    break;
                case SpotifyPlayResult.NoDevice:
                    OpenApp();
                    PlayFailed?.Invoke("O Spotify não apareceu como aparelho. Dê play uma vez nele e tente de novo");
                    break;
                case SpotifyPlayResult.NotConnected:
                    PlayFailed?.Invoke("Conecte as playlists do Spotify pelo ícone perto do relógio");
                    break;
                default:
                    PlayFailed?.Invoke("O Spotify recusou: " + _spotify.LastError);
                    break;
            }
        }
        catch (Exception ex) { PlayFailed?.Invoke("Não consegui tocar: " + ex.Message); }
    }

    public async Task<(List<PlaylistItem> items, string error)> GetPlaylistsAsync()
    {
        if (_spotify == null || !_spotify.IsConnected) return (new(), "playlists não conectadas");
        return await _spotify.GetPlaylistsAsync();
    }

    public void ShowPlayer() => OpenApp();

    public void SetBanner(string text) { }

    public Task ShutdownAsync()
    {
        _poll.Stop();
        return Task.CompletedTask;
    }

    private void OpenApp()
    {
        if (Service.Id == ServiceId.Spotify) { OpenUri("spotify:"); return; }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (Directory.Exists(Path.Combine(local, "Packages", AppleMusicPackage)))
        {
            try { Process.Start("explorer.exe", $"shell:AppsFolder\\{AppleMusicPackage}!App"); return; } catch { }
        }
        var itunes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "iTunes", "iTunes.exe");
        if (File.Exists(itunes)) { try { Process.Start(itunes); return; } catch { } }
        // nenhum dos dois instalado: abre a página do Apple Music na Microsoft Store
        OpenUri("ms-windows-store://pdp/?ProductId=9PFHDD62MXS1");
    }

    private void OpenUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Diag?.Invoke($"Abrir {uri}: {ex.Message}"); }
    }
}
