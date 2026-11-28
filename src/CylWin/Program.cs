using System.Runtime.CompilerServices;

namespace CylWin;

/// <summary>
/// Entrada do Cyl Win. Normal: abre o app (WPF). Com "--vigia PID": vira o vigia da barra do
/// Windows — um processo sem janela e sem WPF que só espera o Cyl Win terminar (sem consultar
/// nada: o Windows acorda o vigia quando o processo some) e devolve a barra se ninguém devolveu.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == TaskbarHider.WatchArg && int.TryParse(args[1], out int pid))
            return TaskbarHider.RunWatch(pid);
        if (args.Length >= 1 && args[0] == "--autoteste") return SelfTest();
        RunApp();
        return 0;
    }

    /// <summary>
    /// "--autoteste": monta as telas sem mostrar nada (sem trava de instância única, sem esconder a
    /// barra do Windows) para pegar erro de XAML/estilo antes de trocar a versão que está rodando.
    /// Resultado em %TEMP%\cylwin-autoteste.txt; código 0 = ok.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SelfTest()
    {
        string log = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cylwin-autoteste.txt");
        try
        {
            var app = new App();
            app.InitializeComponent();
            Theme.Load(app.Resources);
            var size = new System.Windows.Size(1200, 60);
            void Lay(System.Windows.FrameworkElement e) { e.Measure(size); e.Arrange(new System.Windows.Rect(e.DesiredSize)); }

            var bar = new TopBar();
            Lay((System.Windows.FrameworkElement)bar.Content);
            var dock = new TaskDock(bar);
            Lay((System.Windows.FrameworkElement)dock.Content);
            var row = new StatRow("Processador", "teste");
            row.Update(42, "42%", StatRow.ForLoad(42));
            Lay(row);
            foreach (var key in app.Resources.MergedDictionaries.SelectMany(d => d.Keys.Cast<object>()).ToList()) _ = app.Resources[key];
            Lay(new IconButton("Bell"));
            System.IO.File.WriteAllText(log, "ok " + DateTime.Now.ToString("s") + " " + bar.FitDebug());
            return 0;
        }
        catch (Exception ex)
        {
            System.IO.File.WriteAllText(log, ex.ToString());
            return 1;
        }
    }

    // separado para o vigia não carregar nada do WPF
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunApp()
    {
        var app = new App();
        app.InitializeComponent();
        Theme.Load(app.Resources); // as cores do tema, antes de qualquer janela
        app.Run();
    }
}
