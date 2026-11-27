using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;

namespace CylWin;

/// <summary>
/// Atalhos do menu do botão direito da barra: sistema (Gerenciador de Tarefas, área de trabalho,
/// Explorador, Configurações, Painel de Controle, Terminal), energia (bloquear, suspender,
/// reiniciar e desligar; os dois últimos pedem confirmação) e o próprio Cyl Win.
/// </summary>
public partial class TopBar
{
    private void MenuTaskMgr_Click(object sender, RoutedEventArgs e) => Run("taskmgr.exe");
    private void MenuExplorer_Click(object sender, RoutedEventArgs e) => Run("explorer.exe");
    private void MenuSettings_Click(object sender, RoutedEventArgs e) => Run("ms-settings:");
    private void MenuControl_Click(object sender, RoutedEventArgs e) => Run("control.exe");

    /// <summary>Mostrar a área de trabalho (o mesmo que Win+D: clicando de novo, as janelas voltam).</summary>
    private void MenuDesktop_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is null) return;
            object? shell = Activator.CreateInstance(type);
            type.InvokeMember("ToggleDesktop", BindingFlags.InvokeMethod, null, shell, null);
            if (shell is not null) Marshal.ReleaseComObject(shell);
        }
        catch { }
    }

    /// <summary>Windows Terminal se estiver instalado; senão o PowerShell. Abre na pasta do usuário.</summary>
    private void MenuTerminal_Click(object sender, RoutedEventArgs e)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        try
        {
            if (File.Exists(wt))
            {
                Process.Start(new ProcessStartInfo(wt) { UseShellExecute = true, WorkingDirectory = home });
                return;
            }
        }
        catch { }
        try { Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = home }); }
        catch { }
    }

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll")]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    private void MenuLock_Click(object sender, RoutedEventArgs e) => LockWorkStation();

    private void MenuSleep_Click(object sender, RoutedEventArgs e) => SetSuspendState(false, false, false);

    private void MenuReboot_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmDialog.Ask("Reiniciar o PC?", "Salve o que estiver aberto: os programas vão fechar e o computador reinicia agora.", "Reiniciar", ""))
            Shutdown("/r /t 0");
    }

    private void MenuShutdown_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmDialog.Ask("Desligar o PC?", "Salve o que estiver aberto: os programas vão fechar e o computador desliga agora.", "Desligar", ""))
            Shutdown("/s /t 0");
    }

    private static void Shutdown(string args)
    {
        try { Process.Start(new ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true }); }
        catch { }
    }
}
