using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CrewRadio;

/// <summary>Capa pronta para o card: imagem pequena (data URL), malha 6x7 de cores e cor de destaque.</summary>
public sealed class CoverInfo
{
    public string Data { get; set; } = "";
    public string[] Mesh { get; set; } = Array.Empty<string>();
    public string Accent { get; set; } = "";
}

/// <summary>
/// Baixa as capas das playlists uma vez e guarda em memória (o menu da rádio desenha os quadrados com elas).
/// Fica em cache em %APPDATA%\CrewRadio\covers.json.
/// </summary>
public sealed class CoverArt
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly Dictionary<string, CoverInfo> _cache = new();
    private readonly HashSet<string> _loading = new();
    private static string CacheFile => Path.Combine(Settings.Folder, "covers.json");

    public CoverArt()
    {
        try
        {
            if (File.Exists(CacheFile))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, CoverInfo>>(File.ReadAllText(CacheFile));
                if (d != null) foreach (var kv in d) _cache[kv.Key] = kv.Value;
            }
        }
        catch { /* cache corrompido: recalcula */ }
    }

    public CoverInfo? Get(string url) => !string.IsNullOrEmpty(url) && _cache.TryGetValue(url, out var c) ? c : null;

    /// <summary>Carrega as capas que faltam. Chama <paramref name="changed"/> uma vez no fim, se algo novo chegou.</summary>
    public async Task LoadMissingAsync(IEnumerable<string> urls, Action changed)
    {
        var todo = urls.Where(u => !string.IsNullOrEmpty(u) && !_cache.ContainsKey(u) && _loading.Add(u)).Distinct().ToList();
        if (todo.Count == 0) return;
        var any = false;
        foreach (var batch in todo.Chunk(6))
        {
            var results = await Task.WhenAll(batch.Select(async u => (u, info: await TryBuildAsync(u))));
            foreach (var (u, info) in results)
            {
                _loading.Remove(u);
                if (info == null) continue;
                _cache[u] = info;
                any = true;
            }
        }
        if (!any) return;
        Save();
        changed();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(CacheFile, JsonSerializer.Serialize(_cache));
        }
        catch { }
    }

    private static async Task<CoverInfo?> TryBuildAsync(string url)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url);
            return Build(bytes);
        }
        catch { return null; }
    }

    private static CoverInfo Build(byte[] bytes)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.StreamSource = new MemoryStream(bytes);
        img.DecodePixelWidth = 160;
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.EndInit();
        img.Freeze();

        var src = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        src.CopyPixels(px, stride, 0);

        // imagem pequena para desenhar no card
        var enc = new JpegBitmapEncoder { QualityLevel = 86 };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        var data = "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());

        // malha 6 colunas x 7 linhas: média de cada bloco, escurecida para o texto branco aparecer
        var mesh = new string[42];
        for (var j = 0; j < 7; j++)
            for (var i = 0; i < 6; i++)
            {
                var (r, g, b) = Average(px, stride, i * w / 6, j * h / 7, (i + 1) * w / 6, (j + 1) * h / 7);
                var (hh, s, v) = ToHsv(r, g, b);
                s = Math.Min(1, s * 1.15);
                v = Math.Min(0.78, v * 0.8);
                mesh[j * 6 + i] = Hex(FromHsv(hh, s, v));
            }

        // destaque: o bloco mais saturado e claro, puxado para uma cor viva
        double best = -1, bh = 340, bs = 0.8;
        for (var j = 0; j < 12; j++)
            for (var i = 0; i < 12; i++)
            {
                var (r, g, b) = Average(px, stride, i * w / 12, j * h / 12, (i + 1) * w / 12, (j + 1) * h / 12);
                var (hh, s, v) = ToHsv(r, g, b);
                var score = s * v;
                if (score > best) { best = score; bh = hh; bs = s; }
            }
        var accent = best < 0.12 ? "#ff2d55" : Hex(FromHsv(bh, Math.Clamp(bs, 0.55, 0.9), 0.98));

        return new CoverInfo { Data = data, Mesh = mesh, Accent = accent };
    }

    private static (double r, double g, double b) Average(byte[] px, int stride, int x0, int y0, int x1, int y1)
    {
        double r = 0, g = 0, b = 0;
        var n = 0;
        x1 = Math.Max(x1, x0 + 1);
        y1 = Math.Max(y1, y0 + 1);
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var o = y * stride + x * 4;
                if (o + 2 >= px.Length) continue;
                b += px[o]; g += px[o + 1]; r += px[o + 2];
                n++;
            }
        return n == 0 ? (0, 0, 0) : (r / n / 255, g / n / 255, b / n / 255);
    }

    private static (double h, double s, double v) ToHsv(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        double h = 0;
        if (d > 1e-6)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }
        if (h < 0) h += 360;
        return (h, max <= 0 ? 0 : d / max, max);
    }

    private static (double r, double g, double b) FromHsv(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return (r + m, g + m, b + m);
    }

    private static string Hex((double r, double g, double b) c) =>
        $"#{(int)Math.Round(c.r * 255):x2}{(int)Math.Round(c.g * 255):x2}{(int)Math.Round(c.b * 255):x2}";
}
