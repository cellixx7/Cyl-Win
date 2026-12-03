using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CylCodeHub;

/// <summary>
/// Autoteste (CylCodeHub.exe --autoteste &lt;pasta&gt; &lt;saida&gt;): abre a pasta como projeto,
/// cria um trabalhador com uma pergunta mínima, espera ele responder (hook Stop), tira um print
/// da janela (PrintWindow, que pega também o terminal) e grava um relatório. Depois fecha.
/// </summary>
internal static class SelfTest
{
    public static void Run(MainWindow w, Hub hub, string folder, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var log = new StringBuilder();
        void L(string s) { log.AppendLine($"{DateTime.Now:HH:mm:ss.fff} {s}"); }
        var p = hub.OpenProject(folder);
        string mode = Environment.GetEnvironmentVariable("CYLHUB_TESTE_MODO") ?? (Environment.GetEnvironmentVariable("CYLHUB_TESTE_ORQ") == "1" ? "orq" : "");
        bool orqMode = mode.Length > 0 && mode is not ("retomar" or "foco" or "bandeja" or "anexo");
        bool trayMode = mode == "bandeja";
        int trayStep = 0; double trayAt = 0; DateTime statusBefore = default;
        int attachStep = 0; double attachAt = 0; string? savedClip = null;
        TerminalTile? tileOf(AgentSession x) => w.TestTile(x);
        AgentSession s;
        if (orqMode)
        {
            s = hub.EnsureOrchestrator(p);
            s.Info.Model = "haiku";
            hub.SessionChanged += x => L($"[{x.Info.Name}] {x.State} · {x.Activity}");
            L("lançando orquestrador, modo " + mode);
            string prompt = mode switch
            {
                // o aviso automático: ele NÃO aguarda; o Hub tem que digitar o aviso no terminal dele
                "aviso" => "Teste do Hub: crie um trabalhador chamado eco (pasta compartilhada, modelo haiku) com a tarefa 'Responda apenas: pong'. NÃO use aguardar: termine sua resposta logo depois de criar, dizendo só 'aguardando aviso'. Quando chegar uma linha [Cyl Hub], leia o resultado com ler_resultado e responda só: FEITO + o que o eco respondeu.",
                "worktree" => "Teste do Hub: crie um trabalhador chamado arvore com isolamento worktree (modelo haiku) e a tarefa 'Crie o arquivo teste.txt com a palavra ola, faça commit, e no RESUMO diga a pasta atual (pwd) e a branch atual'. Use aguardar, leia o resultado e responda só: FEITO + a pasta e a branch que ele informou.",
                _ => "Teste do Hub: crie um trabalhador chamado eco (pasta compartilhada, modelo haiku) com a tarefa 'Responda apenas: pong'. Depois use aguardar, leia o resultado com ler_resultado e me responda só: FEITO + o que o eco respondeu.",
            };
            hub.Launch(s, prompt);
        }
        else
        {
            s = hub.AddAgent(p, new AgentInfo { Name = "teste", Model = "haiku", Task = "teste" });
            s.Changed += x => L($"estado: {x.State} · {x.Activity}");
            // "retomar": simula um Claude que já foi aberto mas fechou antes de salvar a conversa
            if (mode == "retomar") { s.Info.Started = true; L("simulando conversa nunca salva: " + s.Info.SessionId); }
            L("lançando");
            hub.Launch(s, "Responda apenas a palavra: ok. Não use ferramentas.");
        }
        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        bool shot1 = false, shot2 = false, killed = false, poked = false; double pokedAt = 0;
        EasyWindowsTerminalControl.TermPTY? dead = null;
        var trusted = new HashSet<AgentSession>();
        timer.Tick += (_, _) =>
        {
            // pasta de teste criada por mim: responde "Sim, confio" no lugar do usuário
            foreach (var x in hub.Of(p).Where(x => x.State == AgentState.NeedsYou && x.Activity.StartsWith("confirme") && trusted.Add(x)).ToList())
            {
                L($"[{x.Info.Name}] confirmando a pasta de teste");
                var t = x.Term;
                t?.WriteToTerm("\x1b[B");
                Task.Delay(400).ContinueWith(_ => t?.WriteToTerm("\r"));
            }
            if (!shot1 && s.State == AgentState.Working) { shot1 = true; Capture(w, Path.Combine(outDir, "1-abrindo.png")); }
            bool finished = s.State == AgentState.Done && (!orqMode || s.LastResult(false).Contains("FEITO"));
            if (finished && !shot2) { shot2 = true; Capture(w, Path.Combine(outDir, "2-respondeu.png")); }
            // "foco": fecha o Claude e manda escrever no terminal morto (o que o aviso de foco fazia)
            if (mode == "foco" && shot2 && !killed) { killed = true; dead = s.Term; L("matando o claude"); s.Stop(); }
            if (mode == "foco" && killed && !poked && s.State == AgentState.Stopped && dead is { } d)
            {
                poked = true; pokedAt = sw.Elapsed.TotalSeconds;
                L("escrevendo no terminal sem processo");
                Dispatcher.CurrentDispatcher.BeginInvoke(() => { d.CloseStdinToApp(); ((Microsoft.Terminal.Wpf.ITerminalConnection)d).WriteInput("\x1b[I"); });
                Dispatcher.CurrentDispatcher.BeginInvoke(() => L("Hub continua de pé depois da escrita"), DispatcherPriority.Background);
            }
            // "bandeja": X em "minimizar" esconde e mantém tudo rodando; "perguntar" mostra o painel;
            // "fechar" pelo "Sair" da bandeja encerra (o pid do claude vai no relatório para conferir de fora)
            string status = Path.Combine(Config.RunDir, "status.json");
            if (trayMode && shot2 && trayStep == 0)
            {
                trayStep = 1; trayAt = sw.Elapsed.TotalSeconds;
                statusBefore = File.Exists(status) ? File.GetLastWriteTime(status) : default;
                w.TestClose(CloseActions.Background);
                L($"X em minimizar: janela visível={w.IsVisible}, bandeja={w.TestTrayVisible}, claude={s.State}, pid={s.Pid}");
            }
            if (trayMode && trayStep == 1 && sw.Elapsed.TotalSeconds > trayAt + 6)
            {
                trayStep = 2;
                bool alive = false;
                try { using var c = Process.GetProcessById(s.Pid); alive = !c.HasExited; } catch { }
                bool port = File.Exists(Path.Combine(Config.RunDir, "hub.json"));
                L($"6 s em segundo plano: claude vivo={alive}, hub.json={port}, status.json={File.Exists(status)} (regravado={(File.Exists(status) && File.GetLastWriteTime(status) > statusBefore)})");
                w.TestShow();
                L($"reaberto pela bandeja: janela visível={w.IsVisible}, bandeja={w.TestTrayVisible}");
                w.TestClose(CloseActions.Ask);
                L($"X em perguntar: janela visível={w.IsVisible} (painel aberto, nada encerrado), claude={s.State}");
                File.WriteAllText(Path.Combine(outDir, "relatorio.txt"), log.ToString());
            }
            if (trayMode && trayStep == 2 && sw.Elapsed.TotalSeconds > trayAt + 9)
            {
                trayStep = 3; timer.Stop();
                w.TestClose(CloseActions.Background);
                L($"de volta à bandeja; agora \"Sair\": pid do claude={s.Pid}");
                File.WriteAllText(Path.Combine(outDir, "relatorio.txt"), log.ToString());
                w.TestExitFromTray();
                return;
            }
            // "anexo": com o Claude parado no prompt, cola um print, arquivos copiados e um texto de duas
            // linhas pelo Ctrl+V de verdade (teclas simuladas no terminal com foco), tira um print de cada e
            // confere que nada foi enviado (o Claude não volta a trabalhar). O texto do clipboard volta no fim.
            if (mode == "anexo" && shot2)
            {
                double now = sw.Elapsed.TotalSeconds;
                if (attachStep == 0)
                {
                    // fecha algum aviso do Claude Code que esteja na frente do prompt
                    attachStep = 10; attachAt = now;
                    s.Term?.WriteToTerm("\x1b");
                }
                else if (attachStep == 10 && now > attachAt + 2)
                {
                    attachStep = 1; attachAt = now;
                    try { savedClip = Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch { }
                    Directory.CreateDirectory(Path.Combine(outDir, "arquivos"));
                    File.WriteAllText(Path.Combine(outDir, "arquivos", "nota um.txt"), "um");
                    File.WriteAllText(Path.Combine(outDir, "arquivos", "nota2.md"), "dois");
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(64, 32, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var dc = dv.RenderOpen()) dc.DrawRectangle(System.Windows.Media.Brushes.MediumPurple, null, new Rect(0, 0, 64, 32));
                    bmp.Render(dv);
                    Clipboard.SetImage(bmp);
                    int before = Directory.Exists(Attachments.Dir) ? Directory.GetFiles(Attachments.Dir).Length : 0;
                    L($"clipboard com imagem; anexos antes: {before}");
                    PressCtrlV(w, tileOf(s), L);
                }
                else if (attachStep == 1 && now > attachAt + 3)
                {
                    attachStep = 2; attachAt = now;
                    var last = Directory.Exists(Attachments.Dir) ? new DirectoryInfo(Attachments.Dir).GetFiles("*.png").OrderByDescending(f => f.LastWriteTime).FirstOrDefault() : null;
                    L($"imagem salva: {last?.FullName ?? "NENHUMA"} ({last?.Length ?? 0} bytes); claude={s.State}");
                    Capture(w, Path.Combine(outDir, "4-imagem.png"));
                    var list = new System.Collections.Specialized.StringCollection
                    {
                        Path.Combine(outDir, "arquivos", "nota um.txt"), Path.Combine(outDir, "arquivos", "nota2.md"),
                    };
                    Clipboard.SetFileDropList(list);
                    L("clipboard com 2 arquivos");
                    PressCtrlV(w, tileOf(s), L);
                }
                else if (attachStep == 2 && now > attachAt + 3)
                {
                    attachStep = 3; attachAt = now;
                    L($"depois dos arquivos: claude={s.State}");
                    Capture(w, Path.Combine(outDir, "5-arquivos.png"));
                    Clipboard.SetText("linha um do texto colado\r\nlinha dois do texto colado");
                    L("clipboard com texto de 2 linhas");
                    PressCtrlV(w, tileOf(s), L);
                }
                else if (attachStep == 3 && now > attachAt + 4)
                {
                    attachStep = 4; timer.Stop();
                    L($"depois do texto: claude={s.State} (Done/Idle = nada foi enviado)");
                    Capture(w, Path.Combine(outDir, "6-texto.png"));
                    try { if (savedClip is not null) Clipboard.SetText(savedClip); else Clipboard.Clear(); } catch { }
                    File.WriteAllText(Path.Combine(outDir, "relatorio.txt"), log.ToString());
                    hub.RemoveProject(p);
                    Application.Current.Shutdown();
                }
                return;
            }
            if (trayMode) return;
            bool done = mode == "foco" ? poked && sw.Elapsed.TotalSeconds > pokedAt + 3 || sw.Elapsed.TotalSeconds > 120 : (shot2 && sw.Elapsed.TotalSeconds > 20) || s.State == AgentState.Stopped && sw.Elapsed.TotalSeconds > 5 || sw.Elapsed.TotalSeconds > (orqMode ? 300 : 120);
            if (!done) return;
            timer.Stop();
            L($"fim: {s.State} em {sw.Elapsed.TotalSeconds:F0}s; pid={s.Pid}");
            L("resultado: " + s.LastResult(false));
            try { File.Copy(Path.Combine(Config.RunDir, "status.json"), Path.Combine(outDir, "status.json"), true); } catch { L("sem status.json"); }
            Capture(w, Path.Combine(outDir, "3-fim.png"));
            using (var me = Process.GetCurrentProcess())
                L($"memória do Hub: privada {me.PrivateMemorySize64 / 1048576} MB, working set {me.WorkingSet64 / 1048576} MB");
            if (s.Pid > 0)
                try { using var c = Process.GetProcessById(s.Pid); L($"memória do claude.exe: {c.WorkingSet64 / 1048576} MB"); } catch { }
            Native.TrimMemory(true, trimWorkingSet: true);
            using (var me = Process.GetCurrentProcess())
                L($"depois de aparar: privada {me.PrivateMemorySize64 / 1048576} MB, working set {me.WorkingSet64 / 1048576} MB");
            File.WriteAllText(Path.Combine(outDir, "relatorio.txt"), log.ToString());
            foreach (var x in hub.Of(p).ToList()) L($"[{x.Info.Name}] final: {x.State} · resumo: {x.LastResult(true).Replace('\n', ' ')}");
            File.WriteAllText(Path.Combine(outDir, "relatorio.txt"), log.ToString());
            hub.RemoveProject(p);
            Application.Current.Shutdown();
        };
        timer.Start();
    }

    /// <summary>
    /// Ctrl+V de verdade: põe a janela na frente, foca o terminal e aperta as teclas (SendInput), para o
    /// teste passar pelo mesmo caminho do usuário (a mensagem chega na janela nativa do terminal).
    /// </summary>
    private static void PressCtrlV(Window w, TerminalTile? tile, Action<string> log)
    {
        if (tile is null) { log("sem bloco"); return; }
        var h = new WindowInteropHelper(w).Handle;
        w.Activate();
        Native.Activate(h);
        tile.FocusTerminal();
        w.Dispatcher.BeginInvoke(() =>
        {
            var fg = GetForegroundWindow();
            var focus = GetFocusedWindow();
            log($"janela na frente={fg == h}, foco no terminal={tile.OwnsWindow(focus)}");
            keybd_event(0x11, 0, 0, UIntPtr.Zero);          // Ctrl
            keybd_event(0x56, 0, 0, UIntPtr.Zero);          // V
            keybd_event(0x56, 0, 2, UIntPtr.Zero);
            keybd_event(0x11, 0, 2, UIntPtr.Zero);
        }, DispatcherPriority.ApplicationIdle);
    }

    private static IntPtr GetFocusedWindow()
    {
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        return GetGUIThreadInfo(0, ref info) ? info.hwndFocus : IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public RECT rcCaret; }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    private static void Capture(Window w, string file)
    {
        try
        {
            var h = new WindowInteropHelper(w).Handle;
            GetWindowRect(h, out var r);
            int width = r.Right - r.Left, height = r.Bottom - r.Top;
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            IntPtr bmp = CreateCompatibleBitmap(screen, width, height);
            IntPtr old = SelectObject(mem, bmp);
            PrintWindow(h, mem, 2 /*PW_RENDERFULLCONTENT*/);
            SelectObject(mem, old);
            var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(src));
            using var fs = File.Create(file);
            enc.Save(fs);
        }
        catch (Exception ex) { File.WriteAllText(file + ".erro.txt", ex.ToString()); }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
}
