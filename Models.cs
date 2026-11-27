namespace CrewRadio;

/// <summary>Estado atual do player do YouTube Music (vem do Bridge.js).</summary>
public sealed class PlayerState
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Art { get; set; } = "";
    public bool Playing { get; set; }
    public double Time { get; set; }
    public double Duration { get; set; }
    public int Volume { get; set; } = -1;
    public bool LoggedIn { get; set; }
    public bool HasPlayer { get; set; }
    /// <summary>Estado bruto do player do YouTube (-1 não iniciado, 0 fim, 1 tocando, 2 pausa, 3 carregando, 5 parado).</summary>
    public int Ps { get; set; } = -9;
    /// <summary>Anúncio tocando (sem Premium): não é música nova.</summary>
    public bool Ad { get; set; }

    public string TrackKey => Title + "\u0001" + Artist;
}

public sealed class PlaylistItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Thumb { get; set; } = "";
}

/// <summary>Um item do menu da rádio (playlist, aleatório ou abrir player).</summary>
public sealed class MenuEntry
{
    public string Id { get; init; } = "";
    /// <summary>"playlist", "shuffle" ou "player".</summary>
    public string Kind { get; init; } = "playlist";
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Thumb { get; init; } = "";
    public bool Playing { get; init; }
    public bool On { get; init; }
    public Action? OnSelect { get; init; }
}

/// <summary>Um quadrado da faixa de playlists (menu da rádio).</summary>
public sealed class MenuTile
{
    public string Id { get; init; } = "";
    /// <summary>"playlist", "shuffle" ou "player".</summary>
    public string Kind { get; init; } = "playlist";
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    /// <summary>Capa: data:image/... (já baixada) ou URL.</summary>
    public string Cover { get; init; } = "";
    public bool Playing { get; init; }
    public bool On { get; init; }
}

/// <summary>Tudo o que o menu da rádio mostra.</summary>
public sealed class MenuView
{
    public List<MenuTile> Items { get; init; } = new();
    public int Index { get; init; }
    public string NowTitle { get; init; } = "";
    public string NowArtist { get; init; } = "";
    public string Status { get; init; } = "";
    public int Volume { get; init; } = -1;
    /// <summary>Mostrar botões de controle (A/B/LB/RB) em vez de teclas.</summary>
    public bool PadGlyphs { get; init; }
}

public enum RadioCommand
{
    TogglePlay,
    Next,
    Previous,
    Menu,
    VolumeUp,
    VolumeDown,
    MenuUp,
    MenuDown,
    MenuSelect,
    MenuBack,
}
