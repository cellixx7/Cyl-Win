using System.Diagnostics;
using System.IO;
using System.Text;

namespace CylWin;

/// <summary>
/// Troca de versão automática durante o desenvolvimento. O scripts\build-and-update.ps1 compila
/// para "publish-next" (ao lado da pasta "publish" de onde o Cyl Win roda) e grava
/// "update.ready" por último. O Cyl Win vê o marcador, se fecha, um script copia a versão nova
/// por cima e abre de novo, já na sua sessão. Fora dessa estrutura de pastas não faz nada.
/// </summary>
internal static class SelfUpdate
{
    public const string UpdatedArg = "--atualizado";

    private static string ExePath => Environment.ProcessPath ?? "";
    private static string Dir => Path.GetDirectoryName(ExePath) ?? "";
    private static string NextDir => Path.Combine(Path.GetDirectoryName(Dir) ?? "", "publish-next");

    public static string Version =>
        typeof(SelfUpdate).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    /// <summary>Tem versão nova pronta? (o marcador só é gravado depois que a compilação terminou)</summary>
    public static bool Ready()
    {
        try
        {
            return string.Equals(Path.GetFileName(Dir), "publish", StringComparison.OrdinalIgnoreCase)
                   && File.Exists(Path.Combine(NextDir, "update.ready"))
                   && File.Exists(Path.Combine(NextDir, "CylWin.exe"));
        }
        catch { return false; }
    }

    /// <summary>Deixa um script esperando este processo fechar, que copia a nova versão e abre.</summary>
    public static void Apply() => Spawn(update: true);

    /// <summary>Fecha e abre de novo (menu "Reiniciar Cyl Win").</summary>
    public static void Restart() => Spawn(update: false);

    private static void Spawn(bool update)
    {
        int pid = Environment.ProcessId;
        string script = Path.Combine(Path.GetTempPath(), "cylwin-restart.cmd");
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine(":wait");
        sb.AppendLine($"tasklist /fi \"PID eq {pid}\" | find \"{pid}\" >nul && (timeout /t 1 /nobreak >nul & goto wait)");
        if (update)
        {
            sb.AppendLine($"del \"{NextDir}\\update.ready\" >nul 2>&1");
            sb.AppendLine($"xcopy /y /e /q \"{NextDir}\\*\" \"{Dir}\\\" >nul");
            sb.AppendLine($"rmdir /s /q \"{NextDir}\"");
        }
        sb.AppendLine($"start \"\" \"{ExePath}\"{(update ? " " + UpdatedArg : "")}");
        sb.AppendLine("del \"%~f0\"");
        File.WriteAllText(script, sb.ToString(), Encoding.ASCII.GetByteCount(sb.ToString()) == sb.Length ? Encoding.ASCII : new UTF8Encoding(false));
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
        });
    }
}
