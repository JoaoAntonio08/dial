using System.IO;
using Microsoft.Web.WebView2.Core;

namespace CrewRadio;

/// <summary>
/// Um único navegador interno (WebView2) para o player e para o menu: metade dos processos e da memória.
/// </summary>
public static class WebEnv
{
    private static Task<CoreWebView2Environment>? _env;

    public static Task<CoreWebView2Environment> GetAsync() => _env ??= CreateAsync();

    private static Task<CoreWebView2Environment> CreateAsync()
    {
        var dataDir = Path.Combine(Settings.Folder, "WebView2");
        Directory.CreateDirectory(dataDir);
        var args =
            "--autoplay-policy=no-user-gesture-required " +
            "--disable-background-timer-throttling " +
            "--disable-renderer-backgrounding " +
            "--disable-backgrounding-occluded-windows " +
            // O Google "amarra" o login a uma chave do aparelho (Device Bound Session Credentials).
            // O navegador embutido não guarda essa chave entre aberturas, então o Google derruba a
            // conta toda vez que o app reinicia. Sem o recurso, o login fica num cookie comum.
            "--disable-features=DeviceBoundSessions,DeviceBoundSessionCredentials,EnableBoundSessionCredentials," +
            "BoundSessionCredentials,EnableBoundSessionCredentialsSoftwareKeysForManualTesting," +
            // Economia de energia do Chromium que congela página "em segundo plano" (trava a troca de música)
            "IntensiveWakeUpThrottling,CalculateNativeWinOcclusion";
        // Só para diagnóstico: CREWRADIO_DEBUG_PORT=9229 abre o DevTools remoto
        if (int.TryParse(Environment.GetEnvironmentVariable("CREWRADIO_DEBUG_PORT"), out var dbg))
            args += $" --remote-debugging-port={dbg}";
        return CoreWebView2Environment.CreateAsync(null, dataDir, new CoreWebView2EnvironmentOptions(args));
    }
}
