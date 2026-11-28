using System.Windows;

namespace CylWin;

public partial class App : Application
{
    private const string MutexName = "CylWin.SingleInstance";
    private const string ShowEventName = "CylWin.ShowBar";

    private Mutex? _single;
    private EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Só uma instância do Cyl Win por vez. Se já existe uma, avisa ela para mostrar a
        // barra (assim o duplo clique no .exe nunca parece que "não abriu") e sai.
        _single = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }

        // a barra do Windows escondida volta em qualquer saída (normal, atualização ou erro)
        DispatcherUnhandledException += (_, _) => TaskbarHider.Restore();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => TaskbarHider.Restore();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TaskbarHider.Restore();

        // prioridade acima do normal: a barra e a dock respondem na hora mesmo com o PC ocupado
        // (só sobe; se a Tarefa Agendada já abriu com prioridade maior, fica como está)
        try
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            if (me.PriorityClass is System.Diagnostics.ProcessPriorityClass.Normal
                or System.Diagnostics.ProcessPriorityClass.BelowNormal or System.Diagnostics.ProcessPriorityClass.Idle)
                me.PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal;
        }
        catch { }

        // a barra do Windows some antes de montar o resto (no logon ela nem chega a aparecer direito)
        TaskbarHider.Hide();

        var bar = new TopBar();
        bar.Show();

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var thread = new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(bar.ShowForAWhile);
        }) { IsBackground = true, Name = "CylWin.ShowBar" };
        thread.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        TaskbarHider.Restore();
        _single?.Dispose();
        base.OnExit(e);
    }
}
