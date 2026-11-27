using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dial;

public enum SpotifyPlayResult { Ok, NotConnected, NoDevice, NeedsPremium, Failed }

/// <summary>
/// Web API do Spotify, só para listar as suas playlists e mandar o app tocar uma delas.
/// Cada pessoa usa o próprio Client ID (app grátis em developer.spotify.com); o login é feito no
/// navegador, pelo fluxo PKCE (sem senha e sem segredo guardados aqui). O token fica protegido pelo
/// Windows (DPAPI) em %APPDATA%\Dial\spotify.dat.
/// </summary>
public sealed class SpotifyApi
{
    public const int Port = 47823;
    public const string RedirectUri = "http://127.0.0.1:47823/callback";
    private const string Scopes = "playlist-read-private playlist-read-collaborative user-read-playback-state user-modify-playback-state";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Dial.spotify");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly Settings _settings;
    private TokenSet? _token;

    private sealed class TokenSet
    {
        public string Access { get; set; } = "";
        public string Refresh { get; set; } = "";
        public DateTime Expires { get; set; }
    }

    private static string TokenFile => Path.Combine(Settings.Folder, "spotify.dat");

    public string LastError { get; private set; } = "";

    public SpotifyApi(Settings settings)
    {
        _settings = settings;
        Reload();
    }

    public bool IsConnected => !string.IsNullOrWhiteSpace(_settings.SpotifyClientId) && !string.IsNullOrEmpty(_token?.Refresh);

    /// <summary>Lê de novo o token do disco (outra janela pode ter conectado).</summary>
    public void Reload()
    {
        _token = null;
        try
        {
            if (!File.Exists(TokenFile)) return;
            var raw = ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), Entropy, DataProtectionScope.CurrentUser);
            _token = JsonSerializer.Deserialize<TokenSet>(raw);
        }
        catch { _token = null; }
    }

    private void SaveToken()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            if (_token == null) { File.Delete(TokenFile); return; }
            var raw = JsonSerializer.SerializeToUtf8Bytes(_token);
            File.WriteAllBytes(TokenFile, ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser));
        }
        catch { }
    }

    public void Disconnect()
    {
        _token = null;
        SaveToken();
    }

    // ----------------- login (PKCE) -----------------

    /// <summary>
    /// Abre a página de autorização do Spotify no navegador e espera a volta em 127.0.0.1.
    /// </summary>
    public async Task<bool> ConnectAsync(string clientId, CancellationToken ct)
    {
        LastError = "";
        clientId = clientId.Trim();
        var verifier = B64Url(RandomNumberGenerator.GetBytes(64));
        var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = B64Url(RandomNumberGenerator.GetBytes(16));

        var listener = new TcpListener(IPAddress.Loopback, Port);
        try { listener.Start(); }
        catch (Exception ex) { LastError = $"a porta {Port} está em uso ({ex.Message})"; return false; }

        try
        {
            var url = "https://accounts.spotify.com/authorize"
                      + "?client_id=" + Uri.EscapeDataString(clientId)
                      + "&response_type=code"
                      + "&redirect_uri=" + Uri.EscapeDataString(RedirectUri)
                      + "&code_challenge_method=S256"
                      + "&code_challenge=" + challenge
                      + "&state=" + state
                      + "&scope=" + Uri.EscapeDataString(Scopes);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(ct);
                using var stream = client.GetStream();
                var line = await ReadRequestLineAsync(stream, ct);
                // "GET /callback?code=...&state=... HTTP/1.1"
                var parts = line.Split(' ');
                if (parts.Length < 2 || !parts[1].StartsWith("/callback", StringComparison.Ordinal))
                {
                    await RespondAsync(stream, 404, "", ct);
                    continue;
                }
                var q = System.Web.HttpUtility.ParseQueryString(parts[1].Contains('?') ? parts[1][(parts[1].IndexOf('?') + 1)..] : "");
                if (!string.IsNullOrEmpty(q["error"]) || q["state"] != state || string.IsNullOrEmpty(q["code"]))
                {
                    LastError = q["error"] == "access_denied" ? "a autorização foi cancelada" : (q["error"] ?? "resposta inválida do Spotify");
                    await RespondAsync(stream, 200, Page("Não deu certo", "Volte ao Dial e tente de novo."), ct);
                    return false;
                }

                var ok = await ExchangeAsync(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = q["code"]!,
                    ["redirect_uri"] = RedirectUri,
                    ["client_id"] = clientId,
                    ["code_verifier"] = verifier,
                });
                await RespondAsync(stream, 200, ok
                    ? Page("Pronto", "O Dial já pode ler as suas playlists. Pode fechar esta aba.")
                    : Page("Não deu certo", "O Spotify recusou o login (" + LastError + "). Volte ao Dial e confira o Client ID."), ct);
                if (ok)
                {
                    _settings.SpotifyClientId = clientId;
                    _settings.Save();
                }
                return ok;
            }
        }
        catch (OperationCanceledException) { LastError = "tempo esgotado esperando a autorização"; return false; }
        catch (Exception ex) { LastError = ex.Message; return false; }
        finally { listener.Stop(); }
    }

    private static async Task<string> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[8192];
        var total = 0;
        while (total < buf.Length)
        {
            var n = await stream.ReadAsync(buf.AsMemory(total), ct);
            if (n == 0) break;
            total += n;
            var text = Encoding.ASCII.GetString(buf, 0, total);
            var end = text.IndexOf("\r\n", StringComparison.Ordinal);
            if (end >= 0) return text[..end];
        }
        return Encoding.ASCII.GetString(buf, 0, total);
    }

    private static async Task RespondAsync(NetworkStream stream, int code, string html, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {code} {(code == 200 ? "OK" : "Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    private static string Page(string title, string text) =>
        "<!doctype html><meta charset=utf-8><title>Dial</title>" +
        "<body style=\"margin:0;height:100vh;display:grid;place-items:center;background:#111114;color:#fff;font-family:Bahnschrift,Segoe UI,sans-serif\">" +
        $"<div style=\"max-width:420px;padding:24px\"><div style=\"color:#ff2d55;font-size:12px;letter-spacing:.2em\">DIAL</div>" +
        $"<h1 style=\"font-weight:600;margin:.3em 0\">{WebUtility.HtmlEncode(title)}</h1>" +
        $"<p style=\"color:#9a9aa6;line-height:1.5\">{WebUtility.HtmlEncode(text)}</p></div>";

    private async Task<bool> ExchangeAsync(Dictionary<string, string> form)
    {
        try
        {
            using var res = await Http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form));
            var json = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!res.IsSuccessStatusCode)
            {
                LastError = root.TryGetProperty("error_description", out var d) ? d.GetString() ?? "" : $"HTTP {(int)res.StatusCode}";
                if (root.TryGetProperty("error", out var e) && e.GetString() == "invalid_grant") { _token = null; SaveToken(); }
                return false;
            }
            var t = _token ?? new TokenSet();
            t.Access = root.GetProperty("access_token").GetString() ?? "";
            if (root.TryGetProperty("refresh_token", out var r) && r.GetString() is { Length: > 0 } rt) t.Refresh = rt;
            t.Expires = DateTime.UtcNow.AddSeconds(root.TryGetProperty("expires_in", out var x) ? x.GetInt32() : 3600);
            _token = t;
            SaveToken();
            return true;
        }
        catch (Exception ex) { LastError = ex.Message; return false; }
    }

    private async Task<string?> AccessTokenAsync()
    {
        if (!IsConnected) return null;
        if (_token!.Expires > DateTime.UtcNow.AddMinutes(1) && _token.Access.Length > 0) return _token.Access;
        var ok = await ExchangeAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = _token.Refresh,
            ["client_id"] = _settings.SpotifyClientId.Trim(),
        });
        return ok ? _token?.Access : null;
    }

    private async Task<HttpResponseMessage?> SendAsync(HttpMethod method, string url, string? json = null)
    {
        var token = await AccessTokenAsync();
        if (token == null) return null;
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        else if (method == HttpMethod.Put) req.Content = new StringContent("", Encoding.UTF8, "application/json");
        return await Http.SendAsync(req);
    }

    // ----------------- playlists e reprodução -----------------

    public async Task<(List<PlaylistItem> items, string error)> GetPlaylistsAsync()
    {
        var items = new List<PlaylistItem>();
        try
        {
            string? url = "https://api.spotify.com/v1/me/playlists?limit=50";
            for (var page = 0; url != null && page < 6; page++)
            {
                using var res = await SendAsync(HttpMethod.Get, url);
                if (res == null) return (items, "a conexão com o Spotify expirou, conecte de novo");
                if (!res.IsSuccessStatusCode) return (items, $"o Spotify respondeu {(int)res.StatusCode}");
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                foreach (var it in root.GetProperty("items").EnumerateArray())
                {
                    if (it.ValueKind != JsonValueKind.Object) continue;
                    var owner = it.TryGetProperty("owner", out var o) && o.TryGetProperty("display_name", out var dn) ? dn.GetString() ?? "" : "";
                    var count = Count(it, "tracks") ?? Count(it, "items");
                    var thumb = "";
                    if (it.TryGetProperty("images", out var imgs) && imgs.ValueKind == JsonValueKind.Array && imgs.GetArrayLength() > 0)
                        thumb = imgs[imgs.GetArrayLength() > 1 ? 1 : 0].GetProperty("url").GetString() ?? "";
                    items.Add(new PlaylistItem
                    {
                        Id = it.GetProperty("id").GetString() ?? "",
                        Title = it.TryGetProperty("name", out var n) ? n.GetString() ?? "Playlist" : "Playlist",
                        Subtitle = string.Join(" · ", new[] { owner, count is > 0 ? $"{count} músicas" : "" }.Where(x => x.Length > 0)),
                        Thumb = thumb,
                    });
                }
                url = root.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            }
            return (items, "");
        }
        catch (Exception ex) { return (items, ex.Message); }
    }

    private static int? Count(JsonElement e, string name) =>
        e.TryGetProperty(name, out var t) && t.ValueKind == JsonValueKind.Object && t.TryGetProperty("total", out var tot) && tot.ValueKind == JsonValueKind.Number
            ? tot.GetInt32() : null;

    public async Task<SpotifyPlayResult> PlayAsync(string playlistId, bool shuffle)
    {
        LastError = "";
        if (!IsConnected) return SpotifyPlayResult.NotConnected;
        try
        {
            var device = await PickDeviceAsync();
            if (device == null) return SpotifyPlayResult.NoDevice;
            var dev = "device_id=" + Uri.EscapeDataString(device);

            using (var res = await SendAsync(HttpMethod.Put, "https://api.spotify.com/v1/me/player/shuffle?state=" + (shuffle ? "true" : "false") + "&" + dev))
                if (res?.StatusCode == HttpStatusCode.Forbidden) return SpotifyPlayResult.NeedsPremium;

            var body = JsonSerializer.Serialize(new { context_uri = "spotify:playlist:" + playlistId });
            using var play = await SendAsync(HttpMethod.Put, "https://api.spotify.com/v1/me/player/play?" + dev, body);
            if (play == null) return SpotifyPlayResult.NotConnected;
            if (play.IsSuccessStatusCode) return SpotifyPlayResult.Ok;
            LastError = $"HTTP {(int)play.StatusCode}";
            return play.StatusCode switch
            {
                HttpStatusCode.Forbidden => SpotifyPlayResult.NeedsPremium,
                HttpStatusCode.NotFound => SpotifyPlayResult.NoDevice,
                _ => SpotifyPlayResult.Failed,
            };
        }
        catch (Exception ex) { LastError = ex.Message; return SpotifyPlayResult.Failed; }
    }

    /// <summary>O aparelho ativo, ou o Spotify deste PC.</summary>
    private async Task<string?> PickDeviceAsync()
    {
        using var res = await SendAsync(HttpMethod.Get, "https://api.spotify.com/v1/me/player/devices");
        if (res == null || !res.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        string? active = null, thisPc = null, computer = null, any = null;
        foreach (var d in doc.RootElement.GetProperty("devices").EnumerateArray())
        {
            if (d.TryGetProperty("is_restricted", out var r) && r.ValueKind == JsonValueKind.True) continue;
            var id = d.TryGetProperty("id", out var i) ? i.GetString() : null;
            if (string.IsNullOrEmpty(id)) continue;
            var name = d.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var type = d.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            if (d.TryGetProperty("is_active", out var a) && a.ValueKind == JsonValueKind.True) active ??= id;
            if (name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) thisPc ??= id;
            if (type.Equals("Computer", StringComparison.OrdinalIgnoreCase)) computer ??= id;
            any ??= id;
        }
        return thisPc ?? active ?? computer ?? any;
    }

    private static string B64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
