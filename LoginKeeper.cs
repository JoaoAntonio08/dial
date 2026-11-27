using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Dial;

/// <summary>
/// Cofre do login: guarda uma cópia criptografada (DPAPI, só o seu usuário do Windows abre) dos cookies
/// de login do Google/YouTube e devolve se o navegador interno abrir sem eles.
/// São os mesmos cookies que o perfil do WebView2 já guarda no disco; nada sai do computador.
/// </summary>
public static class LoginKeeper
{
    private static readonly string FilePath = Path.Combine(Settings.Folder, "login.bin");
    private static readonly string[] Sites =
    {
        "https://music.youtube.com", "https://www.youtube.com", "https://accounts.google.com", "https://www.google.com",
    };
    private static readonly string[] LoginNames = { "SAPISID", "__Secure-3PAPISID", "SID", "__Secure-3PSID", "LOGIN_INFO" };

    private sealed class Saved
    {
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
        public string Domain { get; set; } = "";
        public string Path { get; set; } = "/";
        public DateTime Expires { get; set; }
        public bool Session { get; set; }
        public bool HttpOnly { get; set; }
        public bool Secure { get; set; }
        public int SameSite { get; set; }
    }

    public static bool HasBackup => File.Exists(FilePath);

    private static async Task<List<CoreWebView2Cookie>> ReadAsync(CoreWebView2CookieManager cm)
    {
        var all = new Dictionary<string, CoreWebView2Cookie>();
        foreach (var site in Sites)
            foreach (var c in await cm.GetCookiesAsync(site))
                all[$"{c.Domain}|{c.Path}|{c.Name}"] = c;
        return all.Values.ToList();
    }

    /// <summary>Quais cookies de login existem agora (só nomes, para o log).</summary>
    public static async Task<string> DescribeAsync(CoreWebView2CookieManager cm)
    {
        var names = (await ReadAsync(cm)).Select(c => c.Name).Where(n => LoginNames.Contains(n)).Distinct().ToList();
        return names.Count == 0 ? "nenhum" : string.Join(",", names);
    }

    public static async Task<bool> HasLoginCookiesAsync(CoreWebView2CookieManager cm) =>
        (await ReadAsync(cm)).Any(c => LoginNames.Contains(c.Name));

    /// <summary>Salva a cópia (só quando há login de verdade).</summary>
    public static async Task<int> SaveAsync(CoreWebView2CookieManager cm)
    {
        var list = await ReadAsync(cm);
        if (!list.Any(c => LoginNames.Contains(c.Name))) return 0;
        var data = list.Select(c => new Saved
        {
            Name = c.Name, Value = c.Value, Domain = c.Domain, Path = c.Path,
            Expires = c.Expires, Session = c.IsSession, HttpOnly = c.IsHttpOnly, Secure = c.IsSecure,
            SameSite = (int)c.SameSite,
        }).ToList();
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data));
        // "CrewRadio.login" é do nome antigo; continua igual para abrir os cofres já gravados
        var enc = ProtectedData.Protect(bytes, Encoding.UTF8.GetBytes("CrewRadio.login"), DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Settings.Folder);
        var tmp = FilePath + ".tmp";
        await File.WriteAllBytesAsync(tmp, enc);
        File.Move(tmp, FilePath, overwrite: true);
        return data.Count;
    }

    /// <summary>Devolve os cookies salvos para o navegador. Retorna quantos entraram.</summary>
    public static int Restore(CoreWebView2CookieManager cm)
    {
        if (!File.Exists(FilePath)) return 0;
        List<Saved>? data;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Encoding.UTF8.GetBytes("CrewRadio.login"), DataProtectionScope.CurrentUser);
            data = JsonSerializer.Deserialize<List<Saved>>(Encoding.UTF8.GetString(bytes));
        }
        catch { Forget(); return 0; }
        if (data == null) return 0;
        var ok = 0;
        foreach (var s in data)
        {
            try
            {
                if (!s.Session && s.Expires < DateTime.Now) continue;
                var c = cm.CreateCookie(s.Name, s.Value, s.Domain, s.Path);
                if (!s.Session) c.Expires = s.Expires;
                c.IsHttpOnly = s.HttpOnly;
                c.IsSecure = s.Secure;
                c.SameSite = (CoreWebView2CookieSameSiteKind)s.SameSite;
                cm.AddOrUpdateCookie(c);
                ok++;
            }
            catch { /* um cookie ruim não impede os outros */ }
        }
        return ok;
    }

    public static void Forget()
    {
        try { File.Delete(FilePath); } catch { }
    }
}
