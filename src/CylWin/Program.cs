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
        RunApp();
        return 0;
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
