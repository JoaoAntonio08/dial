using System.IO;

namespace Dial;

/// <summary>
/// Atalho do Dial no Menu Iniciar (por usuário). É ele que faz o Dial aparecer quando você digita
/// "Dial" na busca do Windows. Como o Dial é um .exe solto (sem instalador), o atalho é criado na
/// primeira abertura e corrigido se o .exe mudar de pasta.
/// </summary>
public static class StartMenu
{
    private static string ShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Dial.lnk");

    /// <summary>Cria ou corrige o atalho. Devolve o que fez, para o log ("" se já estava certo).</summary>
    public static string Ensure()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !exe.EndsWith("Dial.exe", StringComparison.OrdinalIgnoreCase)) return "";
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return "atalho: WScript.Shell indisponível";
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                var existed = File.Exists(ShortcutPath);
                if (existed)
                {
                    dynamic current = shell.CreateShortcut(ShortcutPath);
                    string target = current.TargetPath;
                    if (string.Equals(target, exe, StringComparison.OrdinalIgnoreCase)) return "";
                }
                dynamic link = shell.CreateShortcut(ShortcutPath);
                link.TargetPath = exe;
                link.WorkingDirectory = Path.GetDirectoryName(exe);
                link.IconLocation = exe + ",0";
                link.Description = "Rádio do PC: YouTube Music, Spotify, Deezer, SoundCloud ou Apple Music por cima da tela";
                link.Save();
                return existed ? "atalho do Menu Iniciar apontado para " + exe : "atalho criado no Menu Iniciar";
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }
        catch (Exception ex) { return "atalho do Menu Iniciar: " + ex.Message; }
    }
}
