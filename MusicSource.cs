namespace Dial;

/// <summary>Os serviços de música que o Dial sabe usar.</summary>
public enum ServiceId { YouTubeMusic, Spotify, Deezer, SoundCloud, AppleMusic }

public sealed class ServiceInfo
{
    public ServiceId Id { get; init; }
    public string Name { get; init; } = "";
    /// <summary>true: toca dentro do Dial (navegador interno). false: usa o app oficial instalado.</summary>
    public bool Embedded { get; init; }
    /// <summary>Uma linha explicando como funciona, para a tela de escolha.</summary>
    public string Note { get; init; } = "";
}

public static class Services
{
    public static readonly IReadOnlyList<ServiceInfo> All = new[]
    {
        new ServiceInfo { Id = ServiceId.YouTubeMusic, Name = "YouTube Music", Embedded = true,
            Note = "Toca dentro do Dial. Entre com a conta Google e as suas playlists aparecem no menu." },
        new ServiceInfo { Id = ServiceId.Spotify, Name = "Spotify", Embedded = false,
            Note = "Usa o app do Spotify instalado no PC. O Dial controla e mostra o que está tocando." },
        new ServiceInfo { Id = ServiceId.Deezer, Name = "Deezer", Embedded = true,
            Note = "Toca dentro do Dial. Entre com a sua conta Deezer e as suas playlists aparecem no menu." },
        new ServiceInfo { Id = ServiceId.SoundCloud, Name = "SoundCloud", Embedded = true,
            Note = "Toca dentro do Dial. Entre com a sua conta e as playlists e curtidas aparecem no menu." },
        new ServiceInfo { Id = ServiceId.AppleMusic, Name = "Apple Music", Embedded = false,
            Note = "Usa o app Apple Music (ou o iTunes) instalado no PC. O Dial controla e mostra o que está tocando." },
    };

    public static ServiceInfo Get(ServiceId id) => All.First(s => s.Id == id);

    public static bool TryParse(string? text, out ServiceId id) =>
        Enum.TryParse(text, ignoreCase: true, out id) && Enum.IsDefined(id);
}

/// <summary>
/// De onde vem a música. O resto do app (menu, aviso de música nova, atalhos) só conversa com isto,
/// sem saber se é uma página dentro do Dial ou um app controlado pelo Windows.
/// </summary>
public interface IMusicSource
{
    ServiceInfo Service { get; }
    bool IsReady { get; }
    PlayerState LastState { get; }

    /// <summary>Consegue listar playlists para o menu.</summary>
    bool HasLibrary { get; }
    /// <summary>Texto do quadrado "abrir" no menu (ex.: "Abrir player", "Abrir o Spotify").</summary>
    string OpenLabel { get; }
    /// <summary>Playlists que entram no menu mesmo sem vir da biblioteca (ex.: Músicas curtidas do YouTube Music).</summary>
    IReadOnlyList<PlaylistItem> BuiltInPlaylists { get; }
    /// <summary>Como pedir para a pessoa entrar na conta de novo.</summary>
    string LoginHint { get; }

    event Action<PlayerState>? PlayerStateChanged;
    event Action? BridgeReady;
    event Action<string>? PlayFailed;
    event Action<string>? Diag;

    Task InitAsync(bool firstRun);
    void TogglePlay();
    void Next();
    void Previous();
    Task<int> VolumeByAsync(int delta);
    void PlayPlaylist(string id, bool shuffle);
    Task<(List<PlaylistItem> items, string error)> GetPlaylistsAsync();
    /// <summary>Mostra o player (página) ou abre o app oficial.</summary>
    void ShowPlayer();
    void SetBanner(string text);
    Task ShutdownAsync();
}

/// <summary>Como cada serviço que toca dentro do Dial é aberto e controlado.</summary>
public sealed class WebServiceSpec
{
    public required ServiceInfo Service { get; init; }
    public required string Home { get; init; }
    /// <summary>Domínio do site (links para fora dele abrem no navegador padrão).</summary>
    public required string Host { get; init; }
    /// <summary>Arquivo em Bridges/ injetado na página.</summary>
    public required string Bridge { get; init; }
    public required Func<string, string> PlaylistUrl { get; init; }
    /// <summary>A página aberta já é a playlist pedida (durante a troca a página antiga ainda manda estado).</summary>
    public required Func<string, string, bool> IsOnPlaylist { get; init; }
    /// <summary>Login do Google: guarda uma cópia dos cookies (o Google às vezes derruba a sessão).</summary>
    public bool GoogleLogin { get; init; }
    public IReadOnlyList<PlaylistItem> BuiltIn { get; init; } = Array.Empty<PlaylistItem>();
    public string LoginHint { get; init; } = "";

    public static WebServiceSpec For(ServiceId id) => id switch
    {
        ServiceId.YouTubeMusic => new WebServiceSpec
        {
            Service = Services.Get(id),
            Home = "https://music.youtube.com/",
            Host = "music.youtube.com",
            Bridge = "YouTubeMusic.js",
            // as curtidas (LM) só abrem pela página da playlist; as outras já entram tocando em /watch
            PlaylistUrl = pid => pid == "LM"
                ? "https://music.youtube.com/playlist?list=LM"
                : "https://music.youtube.com/watch?list=" + Uri.EscapeDataString(pid),
            IsOnPlaylist = (url, pid) => (url.Contains("/watch") || url.Contains("/playlist"))
                                         && url.Contains("list=" + Uri.EscapeDataString(pid)),
            GoogleLogin = true,
            BuiltIn = new[] { new PlaylistItem { Id = "LM", Title = "Músicas curtidas", Subtitle = "Automática" } },
            LoginHint = "Clique em “Fazer login” no canto superior direito do YouTube Music.",
        },
        ServiceId.Deezer => new WebServiceSpec
        {
            Service = Services.Get(id),
            Home = "https://www.deezer.com/br/",
            Host = "deezer.com",
            Bridge = "Deezer.js",
            PlaylistUrl = pid => "https://www.deezer.com/br/playlist/" + Uri.EscapeDataString(pid),
            IsOnPlaylist = (url, pid) => url.Contains("/playlist/" + pid),
            LoginHint = "Clique em “Entrar” no canto superior direito do Deezer.",
        },
        ServiceId.SoundCloud => new WebServiceSpec
        {
            Service = Services.Get(id),
            Home = "https://soundcloud.com/discover",
            Host = "soundcloud.com",
            Bridge = "SoundCloud.js",
            // no SoundCloud o "id" é o caminho da playlist (ex.: /fulano/sets/nome ou /you/likes)
            PlaylistUrl = path => "https://soundcloud.com" + path,
            IsOnPlaylist = (url, path) => Uri.TryCreate(url, UriKind.Absolute, out var u)
                                          && u.AbsolutePath.TrimEnd('/').Equals(path.TrimEnd('/'), StringComparison.OrdinalIgnoreCase),
            LoginHint = "Clique em “Entrar” no canto superior direito do SoundCloud.",
        },
        _ => throw new ArgumentException("Serviço não toca dentro do Dial: " + id),
    };
}
