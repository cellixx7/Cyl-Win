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
    private OutsideClick? _menuOutside;

    /// <summary>O menu fecha como o da barra de tarefas: clique fora, Esc, Win ou outra janela na frente.</summary>
    private void SetupMenu()
    {
        var menu = Bar.ContextMenu;
        _menuOutside = new OutsideClick(p => Inside(menu, p) || OpenSubmenus(menu).Any(s => Inside(s, p)), () => menu.IsOpen = false);
        menu.Opened += (_, _) => _menuOutside.Start();
        menu.Closed += (_, _) => { _menuOutside.Stop(); Native.TrimMemory(); };
    }

    /// <summary>O ponto (pixels físicos) está dentro do elemento na tela?</summary>
    internal static bool Inside(FrameworkElement el, Native.POINT p)
    {
        try
        {
            if (!el.IsVisible || PresentationSource.FromVisual(el) is null) return false;
            var a = el.PointToScreen(new Point(0, 0));
            var b = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
            return p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X) && p.Y >= Math.Min(a.Y, b.Y) && p.Y <= Math.Max(a.Y, b.Y);
        }
        catch { return false; }
    }

    /// <summary>O conteúdo dos submenus abertos (o "Energia", por exemplo).</summary>
    private static IEnumerable<FrameworkElement> OpenSubmenus(System.Windows.Controls.ItemsControl parent)
    {
        foreach (var item in parent.Items.OfType<System.Windows.Controls.MenuItem>())
        {
            if (!item.IsSubmenuOpen) continue;
            if (item.Template?.FindName("PART_Popup", item) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement child })
                yield return child;
            foreach (var deeper in OpenSubmenus(item)) yield return deeper;
        }
    }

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
        if (ConfirmDialog.Ask("Reiniciar o PC?", "Salve o que estiver aberto: os programas vão fechar e o computador reinicia agora.", "Reiniciar", "Restart"))
            Shutdown("/r /t 0");
    }

    private void MenuShutdown_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmDialog.Ask("Desligar o PC?", "Salve o que estiver aberto: os programas vão fechar e o computador desliga agora.", "Desligar", "Power"))
            Shutdown("/s /t 0");
    }

    private static void Shutdown(string args)
    {
        try { Process.Start(new ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true }); }
        catch { }
    }
}
