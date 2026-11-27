using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dial;

public sealed class ExtraPlaylist
{
    public string Name { get; set; } = "";
    /// <summary>Só no YouTube Music: link da playlist (music.youtube.com/playlist?list=...) ou só o ID.</summary>
    public string Url { get; set; } = "";
}

public sealed class Settings
{
    /// <summary>
    /// Atalhos de teclado. Cada comando aceita vários atalhos.
    /// Formato: "NumPad5", "Ctrl+Alt+Right", "Shift+F9"...
    /// Os comandos Menu* só ficam ativos enquanto o menu está aberto.
    /// </summary>
    public Dictionary<string, List<string>> Keys { get; set; } = DefaultKeys();

    /// <summary>Versão do mapa de atalhos padrão. Se mudar, os atalhos são recriados.</summary>
    public int KeysVersion { get; set; } = CurrentKeysVersion;

    [JsonIgnore]
    public const int CurrentKeysVersion = 2;

    /// <summary>
    /// "Steam": o Steam Input transforma Back + botões em teclas do NumPad (o jogo não recebe nada).
    /// "XInput": o app lê o controle direto (o jogo também recebe os botões).
    /// "Off": sem controle.
    /// </summary>
    public string ControllerMode { get; set; } = "XInput";

    /// <summary>Botão(ões) que se segura no controle no modo XInput: "Back", "Start", "LB+RB", "LThumb", "RThumb".</summary>
    public string ControllerModifier { get; set; } = "Back";

    [JsonIgnore]
    public bool UseXInput => string.Equals(ControllerMode, "XInput", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool UseSteamInput => string.Equals(ControllerMode, "Steam", StringComparison.OrdinalIgnoreCase);

    /// <summary>TopRight, TopLeft, TopCenter, BottomCenter.</summary>
    public string OverlayPosition { get; set; } = "TopCenter";

    /// <summary>Versão do visual (para migrar configurações antigas).</summary>
    public int UiVersion { get; set; }

    /// <summary>Quanto tempo o card "tocando agora" fica na tela.</summary>
    public double CardSeconds { get; set; } = 6;

    public int VolumeStep { get; set; } = 10;

    /// <summary>Embaralhar ao escolher uma playlist no menu.</summary>
    public bool Shuffle { get; set; } = false;

    /// <summary>Playlists extras que você queira fixar no menu (além das da sua biblioteca).</summary>
    public List<ExtraPlaylist> ExtraPlaylists { get; set; } = new();

    public bool FirstRun { get; set; } = true;

    /// <summary>De onde vem a música: YouTubeMusic, Spotify, Deezer, SoundCloud ou AppleMusic. Vazio = perguntar.</summary>
    public string Service { get; set; } = "";

    /// <summary>Client ID do seu app em developer.spotify.com (só para ver as playlists do Spotify no menu).</summary>
    public string SpotifyClientId { get; set; } = "";

    [JsonIgnore]
    public static string Folder { get; } = ResolveFolder();

    /// <summary>
    /// %APPDATA%\Dial. Quem vinha do nome antigo (Crew Radio) tem a pasta levada para cá na primeira
    /// abertura: configurações, playlists e o perfil do navegador (login) vão junto.
    /// </summary>
    private static string ResolveFolder()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var folder = Path.Combine(appData, "Dial");
        var old = Path.Combine(appData, "CrewRadio");
        try
        {
            if (!Directory.Exists(folder) && Directory.Exists(old)) Directory.Move(old, folder);
        }
        catch { /* pasta antiga em uso: começa do zero na nova */ }
        return folder;
    }

    [JsonIgnore]
    public static string FilePath => Path.Combine(Folder, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    /// <summary>
    /// O NumPad também é o que o Steam Input envia quando você segura Back no controle:
    /// ↑ = NumPad8 · ↓ = NumPad2 · ← = NumPad4 · → = NumPad6 · A = NumPad5 · B = NumPad0 · RB = + · LB = −
    /// MenuUp/MenuDown = playlist anterior/próxima no menu.
    /// </summary>
    public static Dictionary<string, List<string>> DefaultKeys() => new()
    {
        [nameof(RadioCommand.TogglePlay)] = new() { "NumPad5", "NumPad2", "Ctrl+Alt+Space" },
        [nameof(RadioCommand.Next)] = new() { "NumPad6", "Ctrl+Alt+Right" },
        [nameof(RadioCommand.Previous)] = new() { "NumPad4", "Ctrl+Alt+Left" },
        [nameof(RadioCommand.Menu)] = new() { "NumPad0", "NumPad8", "Ctrl+Alt+M" },
        [nameof(RadioCommand.VolumeUp)] = new() { "Add", "Ctrl+Alt+Up" },
        [nameof(RadioCommand.VolumeDown)] = new() { "Subtract", "Ctrl+Alt+Down" },
        [nameof(RadioCommand.MenuUp)] = new() { "NumPad4", "Left", "Up" },
        [nameof(RadioCommand.MenuDown)] = new() { "NumPad6", "Right", "Down" },
        [nameof(RadioCommand.MenuSelect)] = new() { "NumPad5", "NumPad2", "Enter" },
        [nameof(RadioCommand.MenuBack)] = new() { "NumPad0", "NumPad8", "Escape" },
    };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var raw = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<Settings>(raw, JsonOpts) ?? new Settings();
                // Arquivo antigo (sem KeysVersion) ou atalhos de versão anterior: recria os atalhos
                if (!raw.Contains("\"KeysVersion\"") || s.KeysVersion < CurrentKeysVersion)
                {
                    s.Keys = DefaultKeys();
                    s.KeysVersion = CurrentKeysVersion;
                    if (raw.Contains("\"ControllerEnabled\": false")) s.ControllerMode = "Off";
                    s.Save();
                }
                // Quem vinha de antes da escolha de serviço usava o YouTube Music
                if (!raw.Contains("\"Service\""))
                {
                    s.Service = nameof(ServiceId.YouTubeMusic);
                    s.Save();
                }
                // Garante que comandos novos/apagados voltem ao padrão
                foreach (var kv in DefaultKeys())
                    if (!s.Keys.ContainsKey(kv.Key)) s.Keys[kv.Key] = kv.Value;
                return s;
            }
        }
        catch
        {
            // settings corrompido: usa o padrão sem sobrescrever o arquivo do usuário
            return new Settings();
        }
        var fresh = new Settings();
        fresh.Save();
        return fresh;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch { /* sem permissão: segue sem salvar */ }
    }
}
