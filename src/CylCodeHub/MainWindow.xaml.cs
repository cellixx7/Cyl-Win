using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace CylCodeHub;

public partial class MainWindow : Window
{
    private readonly Hub _hub;
    private readonly Dictionary<AgentSession, TerminalTile> _tiles = new();
    private ProjectInfo? _project;
    private TerminalTile? _focused;
    private readonly DispatcherTimer _memTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _closingConfirmed;
    /// <summary>Decidiu encerrar de verdade (não esconder na bandeja).</summary>
    private bool _exiting;
    private bool _finished;
    private TrayIcon? _tray;
    private readonly HashSet<(AgentSession, DateTime)> _flashed = new();

    private Settings S => Config.Current;

    public MainWindow(string? openFolder)
    {
        InitializeComponent();
        Attachments.Install(() => _tiles.Values);
        _hub = new Hub(Dispatcher);
        _hub.LaunchRequested += (s, prompt) => Dispatcher.BeginInvoke(() => DoLaunch(s, prompt));
        _hub.SessionChanged += s => Dispatcher.BeginInvoke(() => OnSessionChanged(s));
        _hub.SessionRemoved += s => Dispatcher.BeginInvoke(() => OnSessionRemoved(s));
        _hub.ApprovalRequested += r => Dispatcher.BeginInvoke(() => ShowApproval(r));
        _hub.OpenFolderRequested += f => Dispatcher.BeginInvoke(() => OpenFromOutside(f));
        // desligar ou sair do Windows: encerra de verdade, sem perguntar nem ir para a bandeja
        Application.Current.SessionEnding += (_, _) => { _exiting = true; _closingConfirmed = true; };

        Width = S.Width;
        Height = S.Height;
        if (S.Maximized) WindowState = WindowState.Maximized;

        SourceInitialized += (_, _) => Native.EnableBlur(new WindowInteropHelper(this).Handle);
        StateChanged += (_, _) =>
        {
            FixMaximized();
            // devolver páginas ao Windows só minimizado: com a janela ativa isso fazia a tela engasgar na volta
            if (WindowState == WindowState.Minimized) Native.TrimMemory(force: true, trimWorkingSet: true);
        };
        Loaded += (_, _) =>
        {
            FixMaximized();
            var start = openFolder is { Length: > 0 } && Directory.Exists(openFolder) ? _hub.OpenProject(openFolder)
                : S.Projects.FirstOrDefault(p => p.Id == S.LastProject) ?? S.Projects.OrderByDescending(p => p.LastUsed).FirstOrDefault();
            foreach (var s in _hub.Sessions) EnsureTile(s);
            Select(start);
            Native.TrimMemory(true, trimWorkingSet: true);
            PlanUsage.Start(Dispatcher);
            if (S.UsageWidgetPinned && App.TestArgs is null) ShowWidget();
            if (App.TestArgs is { } ta) SelfTest.Run(this, _hub, ta.folder, ta.output);
        };
        PlanUsage.Changed += RenderUsage;
        Deactivated += (_, _) => Native.TrimMemory();
        // só guarda os estados que ainda valem (antes a lista crescia para sempre)
        Activated += (_, _) => _flashed.RemoveWhere(x => x.Item1.StateSince != x.Item2);

        _memTimer.Tick += (_, _) => { UpdateMem(); if (IsVisible) RenderUsage(); };
        _memTimer.Start();
        UpdateMem();
    }

    // ---------------- janela ----------------

    private void FixMaximized()
    {
        Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxIcon.Data = LineIcon.Geometry(WindowState == WindowState.Maximized ? "Restore" : "Square");
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // o X (e o Alt+F4) segue a escolha das Configurações; o "Sair" da bandeja, o desligar do
        // Windows e o autoteste encerram de verdade
        if (!_exiting && (App.TestArgs is null || _testClose))
        {
            switch (S.CloseAction)
            {
                case CloseActions.Background: e.Cancel = true; HideToTray(); return;
                case CloseActions.Exit: break;
                default: e.Cancel = true; AskClose(); return;
            }
        }
        int running = _hub.RunningCount;
        if (running > 0 && !_closingConfirmed)
        {
            e.Cancel = true;
            _exiting = false; // se desistir, o próximo X volta a seguir a escolha das Configurações
            if (!IsVisible) ShowFromTray();
            Confirm($"Fechar o Hub encerra {running} Claude{(running > 1 ? "s" : "")} aberto{(running > 1 ? "s" : "")}. As conversas ficam salvas e dá para retomar depois.",
                "Fechar o Hub", () => { _exiting = true; _closingConfirmed = true; Close(); });
            return;
        }
        FinishExit();
        base.OnClosing(e);
    }

    // se o Windows fechar o Hub sem passar pelo Closing (desligar, encerrar sessão), encerra igual
    protected override void OnClosed(EventArgs e)
    {
        FinishExit();
        base.OnClosed(e);
    }

    /// <summary>Encerra de verdade: guarda o tamanho da janela, fecha os Claudes, o servidor e o ícone da bandeja.</summary>
    private void FinishExit()
    {
        if (_finished) return;
        _finished = true;
        if (IsVisible)
        {
            S.Maximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal) { S.Width = Width; S.Height = Height; }
        }
        _widget?.Close();
        _widget = null;
        _hub.Shutdown();
        _tray?.Dispose();
        _tray = null;
    }

    // ---------------- segundo plano (bandeja) ----------------

    /// <summary>"Perguntar": o X mostra este painel (com "lembrar minha escolha").</summary>
    private void AskClose()
    {
        if (!IsVisible) ShowFromTray();
        int running = _hub.RunningCount;
        string claudes = running == 0 ? "nenhum Claude aberto agora" : $"{running} Claude{(running > 1 ? "s" : "")} aberto{(running > 1 ? "s" : "")}";
        var content = new StackPanel();
        content.Children.Add(Text($"Em segundo plano, a janela some e o Hub continua trabalhando ({claudes}): fica um ícone na bandeja, perto do relógio. Clique duas vezes nele para voltar.", true));
        content.Children.Add(Text("Fechar o programa encerra todos os Claudes. As conversas ficam salvas e dá para retomar depois.", false));
        var remember = new CheckBox { Content = "Lembrar minha escolha (dá para mudar nas Configurações)", Margin = new Thickness(0, 14, 0, 0) };
        content.Children.Add(remember);

        Popup? sheet = null;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        Button soft(string label, Action click)
        {
            var b = new Button { Style = Sty("SoftButton"), Content = label, Margin = new Thickness(0, 0, 6, 0) };
            b.Click += (_, _) => click();
            return b;
        }
        void choose(string action)
        {
            sheet!.IsOpen = false;
            if (remember.IsChecked == true) { S.CloseAction = action; Config.Save(); }
            if (action == CloseActions.Background) HideToTray();
            else { _exiting = true; _closingConfirmed = true; Close(); }
        }
        bar.Children.Add(soft("Cancelar", () => sheet!.IsOpen = false));
        bar.Children.Add(soft("Fechar o programa", () => choose(CloseActions.Exit)));
        bar.Children.Add(Primary("Minimizar para segundo plano", () => choose(CloseActions.Background)));
        content.Children.Add(bar);
        sheet = Sheet("Fechar a janela", content, 480, null);
        _askSheet = sheet;
    }
    private Popup? _askSheet;

    /// <summary>Esconde a janela; os Claudes, o servidor MCP e o status.json seguem rodando.</summary>
    private void HideToTray()
    {
        if (WindowState == WindowState.Normal) { S.Width = Width; S.Height = Height; }
        S.Maximized = WindowState == WindowState.Maximized;
        Config.Save();
        if (_askSheet is { IsOpen: true }) _askSheet.IsOpen = false;
        _askSheet = null;
        _tray ??= new TrayIcon(ShowFromTray, ExitFromTray);
        UpdateTrayTip();
        _tray.Visible = true;
        Hide();
        if (!S.TrayHintShown && App.TestArgs is null)
        {
            S.TrayHintShown = true;
            Config.Save();
            _tray.Balloon("O Cyl Code Hub continua rodando", "Os Claudes seguem trabalhando em segundo plano. Clique duas vezes no ícone para abrir; o menu tem \"Sair\".");
        }
        Native.TrimMemory(force: true, trimWorkingSet: true);
    }

    private void ShowFromTray()
    {
        if (_finished) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = S.Maximized ? WindowState.Maximized : WindowState.Normal;
        if (_tray is not null) _tray.Visible = false;
        Native.Activate(new WindowInteropHelper(this).Handle);
        Activate();
        PlanUsage.Poke();
        RenderUsage();
    }

    /// <summary>"Sair" da bandeja: encerra de verdade, como o modo Fechar (pede confirmação se há Claudes abertos).</summary>
    private void ExitFromTray()
    {
        _exiting = true;
        Close();
    }

    // só para o autoteste (CYLHUB_TESTE_MODO=bandeja): aperta o X como se fosse a escolha dada
    private bool _testClose;
    internal void TestClose(string action)
    {
        S.CloseAction = action;
        _testClose = true;
        try { Close(); } finally { _testClose = false; }
    }
    internal bool TestTrayVisible => _tray?.Visible == true;
    internal TerminalTile? TestTile(AgentSession s) => _tiles.TryGetValue(s, out var t) ? t : null;
    internal void TestShow() => ShowFromTray();
    /// <summary>"Sair" da bandeja, já confirmado.</summary>
    internal void TestExitFromTray() { _closingConfirmed = true; ExitFromTray(); }

    private void UpdateTrayTip()
    {
        if (_tray is null) return;
        int n = _hub.RunningCount;
        _tray.Tip = $"Cyl Code Hub · {n} Claude{(n == 1 ? "" : "s")} aberto{(n == 1 ? "" : "s")}";
    }

    private void UpdateMem()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            long mb = p.PrivateMemorySize64 / (1024 * 1024);
            int n = _hub.RunningCount;
            MemText.Text = $"Hub {mb} MB · {n} Claude{(n == 1 ? "" : "s")} aberto{(n == 1 ? "" : "s")}";
            if (_tray?.Visible == true) UpdateTrayTip();
        }
        catch { }
    }

    /// <summary>Outra cópia do Hub (ou o Cyl Win) pediu para abrir uma pasta.</summary>
    private void OpenFromOutside(string folder)
    {
        if (!IsVisible) ShowFromTray();
        Native.Activate(new WindowInteropHelper(this).Handle);
        Activate();
        if (folder.Length > 0 && Directory.Exists(folder))
        {
            var p = _hub.OpenProject(folder);
            Select(p);
        }
    }

    // ---------------- projetos ----------------

    private void Select(ProjectInfo? p)
    {
        _project = p;
        _focused = null;
        if (p is not null)
        {
            S.LastProject = p.Id;
            p.LastUsed = DateTime.Now;
        }
        foreach (var t in _tiles.Values) t.SetFocused(false);
        RenderProjects();
        RenderAgents();
        RenderHeader();
        Layout();
        if (p is not null) foreach (var s in _hub.Of(p)) s.RefreshUsage();
        RenderUsage();
    }

    // ---------------- consumo ----------------

    private UsageWidget? _widget;
    private string _usageSig = "";

    /// <summary>
    /// A seção "Consumo" da lateral: os tokens que os Claudes do projeto aberto gastaram (somados do
    /// histórico de cada um) e os anéis do plano. Só troca o que mudou (chamado a cada hook e a cada 5 s).
    /// </summary>
    private void RenderUsage()
    {
        UIElement project;
        if (_project is null)
            project = new TextBlock { Text = "Abra um projeto para ver o consumo.", Foreground = Res("InkFaint"), FontSize = Theme.TextSmall, TextWrapping = TextWrapping.Wrap };
        else
        {
            var all = _hub.Of(_project).ToList();
            long tokens = all.Sum(s => s.Tokens);
            int used = all.Count(s => s.Tokens > 0);
            var box = new StackPanel { Background = Brushes.Transparent, ToolTip = "Tokens gastos nas conversas dos Claudes deste projeto (entrada nova, saída e escrita de cache), lidos do histórico de cada um." };
            box.Children.Add(new TextBlock { Text = UsageView.TokensText(tokens), FontFamily = Theme.MonoFont, FontSize = Theme.TextTitle, FontWeight = FontWeights.SemiBold });
            box.Children.Add(new TextBlock
            {
                Text = used == 0 ? "Nenhum Claude deste projeto gastou tokens ainda"
                    : $"{_project.Name} · somando {used} Claude{(used == 1 ? "" : "s")}",
                FontSize = Theme.TextCaption, Foreground = Res("InkFaint"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
            });
            project = box;
        }
        var rings = UsageView.SidebarRings();
        string sig = UsageView.Signature(new object[] { project, rings });
        if (sig == _usageSig) return;
        _usageSig = sig;
        ProjectUsage.Content = project;
        PlanRings.Content = rings;
    }

    private void Pin_Click(object? sender, RoutedEventArgs? e)
    {
        if (_widget is not null) HideWidget();
        else ShowWidget();
    }

    private void ShowWidget()
    {
        if (_widget is not null) return;
        _widget = new UsageWidget(_hub, p => { ShowFromTray(); Select(p); }, HideWidget);
        _widget.Show();
        S.UsageWidgetPinned = true;
        Config.Save();
        PinButton.Background = Res("Selected");
        PinButton.Foreground = Res("Accent");
        PinButton.ToolTip = "Desafixar o painel de consumo";
    }

    private void HideWidget()
    {
        _widget?.Close();
        _widget = null;
        S.UsageWidgetPinned = false;
        Config.Save();
        PinButton.ClearValue(BackgroundProperty);
        PinButton.ClearValue(ForegroundProperty);
        PinButton.ToolTip = "Fixar o painel de consumo por cima das outras janelas";
    }

    internal UsageWidget? TestWidget => _widget;
    internal void TestPin() => Pin_Click(null, null);
    internal void TestSelect(ProjectInfo? p) => Select(p);

    private void RenderHeader()
    {
        var p = _project;
        Toolbar.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        TitleProject.Text = p is null ? "" : "·  " + p.Name;
        if (p is null) return;
        ProjectTitle.Text = p.Name;
        ProjectPath.Text = p.Folder + (Guide.IsGitRepo(p.Folder) ? "  ·  git" : "");
        var o = _hub.OrchestratorOf(p);
        OrqText.Text = o is null ? "Orquestrador" : o.Running ? "Orquestrador" : (o.Info.Started ? "Retomar orquestrador" : "Orquestrador");
    }

    private void RenderProjects()
    {
        ProjectsPanel.Children.Clear();
        foreach (var p in S.Projects.OrderByDescending(x => x.LastUsed))
        {
            int running = _hub.Of(p).Count(s => s.Running);
            bool needs = _hub.Of(p).Any(s => s.State == AgentState.NeedsYou);
            var grid = new DockPanel();
            if (running > 0)
            {
                var count = new Border
                {
                    CornerRadius = new CornerRadius(Theme.RadiusBadge), Padding = new Thickness(6, 1, 6, 2), VerticalAlignment = VerticalAlignment.Center,
                    Background = Res(needs ? "WarnBg" : "AccentTint"),
                    Child = new TextBlock { Text = running.ToString(), FontSize = Theme.TextCaption, FontFamily = Theme.MonoFont, FontWeight = FontWeights.SemiBold, Foreground = Res(needs ? "WarnText" : "AccentSoft") },
                };
                DockPanel.SetDock(count, Dock.Right);
                grid.Children.Add(count);
            }
            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            texts.Children.Add(new TextBlock { Text = p.Folder, FontSize = Theme.TextCaption, Foreground = Res("InkFaint"), TextTrimming = TextTrimming.CharacterEllipsis });
            grid.Children.Add(texts);

            var row = new Button { Style = Sty("RowButton"), Content = grid, Background = p == _project ? Res("Selected") : Brushes.Transparent };
            row.Click += (_, _) => Select(p);
            var menu = new ContextMenu();
            menu.Items.Add(Item("Abrir a pasta no Explorer", "Folder", () => Shell("explorer.exe", Quote(p.Folder))));
            menu.Items.Add(Item("Remover da lista", "Trash", () => RemoveProject(p)));
            row.ContextMenu = menu;
            ProjectsPanel.Children.Add(row);
        }
        if (S.Projects.Count == 0)
            ProjectsPanel.Children.Add(new TextBlock { Text = "Nenhum projeto ainda. Use o + para abrir uma pasta.", Foreground = Res("InkFaint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 4, 0), FontSize = Theme.TextSmall });
    }

    private void RenderAgents()
    {
        AgentsPanel.Children.Clear();
        if (_project is null) return;
        var list = _hub.Of(_project).OrderByDescending(s => s.Info.Orchestrator).ThenBy(s => s.Info.Created).ToList();
        foreach (var s in list)
        {
            var dot = new Ellipse { Width = 8, Height = 8, Fill = TerminalTile.StateBrush(s.State), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = s.Info.Orchestrator ? "Orquestrador" : s.Info.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            string sub = s.Running ? (s.State == AgentState.Working ? s.Activity : Hub.StateText(s.State)) : "fechado";
            texts.Children.Add(new TextBlock { Text = sub, FontSize = Theme.TextCaption, Foreground = Res(s.State == AgentState.NeedsYou ? "Warm" : "InkFaint"), TextTrimming = TextTrimming.CharacterEllipsis });
            var dp = new DockPanel();
            DockPanel.SetDock(dot, Dock.Left);
            dp.Children.Add(dot);
            dp.Children.Add(texts);
            var row = new Button { Style = Sty("RowButton"), Content = dp, Background = _tiles.TryGetValue(s, out var t) && t == _focused ? Res("Selected") : Brushes.Transparent };
            row.Click += (_, _) =>
            {
                if (_tiles.TryGetValue(s, out var tile))
                {
                    if (!s.Running) { Resume(tile); return; }
                    s.MarkSeen();
                    tile.FocusTerminal();
                }
            };
            row.MouseDoubleClick += (_, _) => { if (_tiles.TryGetValue(s, out var tile)) ToggleFocus(tile); };
            row.ContextMenu = AgentMenu(s);
            AgentsPanel.Children.Add(row);
        }
        if (list.Count == 0)
            AgentsPanel.Children.Add(new TextBlock { Text = "Nenhum Claude neste projeto.", Foreground = Res("InkFaint"), Margin = new Thickness(4, 4, 4, 0), FontSize = Theme.TextSmall });
    }

    private ContextMenu AgentMenu(AgentSession s)
    {
        var m = new ContextMenu();
        if (_tiles.TryGetValue(s, out var tile))
        {
            if (!s.Running) m.Items.Add(Item("Retomar", "Play", () => Resume(tile)));
            m.Items.Add(Item(tile == _focused ? "Voltar para a grade" : "Ampliar", tile == _focused ? "Grid" : "Expand", () => ToggleFocus(tile)));
            m.Items.Add(Item("Abrir no PowerShell", "External", () => PopOut(tile)));
            if (s.Running) m.Items.Add(Item("Fechar o Claude", "Power", () => s.Stop()));
            if (!s.Info.Orchestrator) m.Items.Add(Item("Remover do projeto", "Trash", () => RemoveAgent(s)));
        }
        return m;
    }

    private void RemoveProject(ProjectInfo p)
    {
        int running = _hub.Of(p).Count(s => s.Running);
        Confirm(running > 0
                ? $"Remover \"{p.Name}\" da lista fecha {running} Claude(s) aberto(s). A pasta e as conversas não são apagadas."
                : $"Remover \"{p.Name}\" da lista? A pasta e as conversas não são apagadas.",
            "Remover", () =>
            {
                _hub.RemoveProject(p);
                Select(_project == p ? S.Projects.OrderByDescending(x => x.LastUsed).FirstOrDefault() : _project);
            });
    }

    private void RemoveAgent(AgentSession s)
    {
        Confirm($"Remover \"{s.Info.Name}\" do projeto? {(s.Running ? "O Claude será fechado. " : "")}A conversa continua salva no Claude Code (/resume).",
            "Remover", () => _hub.RemoveAgent(s));
    }

    // ---------------- blocos ----------------

    private TerminalTile EnsureTile(AgentSession s)
    {
        if (_tiles.TryGetValue(s, out var t)) return t;
        t = new TerminalTile(s);
        t.FocusRequested += ToggleFocus;
        t.ResumeRequested += Resume;
        t.CloseRequested += x => x.Session.Stop();
        t.RemoveRequested += x => RemoveAgent(x.Session);
        t.PopOutRequested += PopOut;
        t.Visibility = Visibility.Collapsed;
        _tiles[s] = t;
        TileHost.Children.Add(t);
        return t;
    }

    private void DoLaunch(AgentSession s, string? prompt)
    {
        var t = EnsureTile(s);
        if (_project != s.Project) Select(s.Project); // o novo Claude aparece na hora
        else Layout();
        t.Launch(_hub.Server, S, prompt);
        Layout();
        RenderAgents();
        RenderProjects();
        RenderHeader();
        UpdateMem();
    }

    private void Resume(TerminalTile t)
    {
        if (_hub.Launch(t.Session) is { } err) Toast(err);
    }

    private DispatcherTimer? _renderTimer;
    private bool _renderCurrent;

    private void OnSessionChanged(AgentSession s)
    {
        // o bloco do terminal é barato (só textos): na hora. As listas da lateral são refeitas do zero,
        // e os hooks chegam a toda hora (cada ferramenta de cada Claude): no máximo a cada 200 ms.
        if (_tiles.TryGetValue(s, out var t)) t.Refresh();
        if (s.Project == _project) _renderCurrent = true;
        if (_renderTimer is null)
        {
            _renderTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
            _renderTimer.Tick += (_, _) =>
            {
                _renderTimer.Stop();
                if (_renderCurrent) { _renderCurrent = false; RenderAgents(); RenderHeader(); RenderUsage(); }
                RenderProjects();
                Layout();
                UpdateMem();
            };
        }
        if (!_renderTimer.IsEnabled) _renderTimer.Start();
        // janela no fundo: pisca na barra de tarefas quando alguém precisa de você ou o orquestrador respondeu
        if (!IsActive && (s.State == AgentState.NeedsYou || (s.State == AgentState.Done && s.Info.Orchestrator)) && _flashed.Add((s, s.StateSince)))
            FlashTaskbar(s.State == AgentState.NeedsYou ? $"{s.Info.Name} precisa de você." : "O orquestrador respondeu.");
    }

    private void OnSessionRemoved(AgentSession s)
    {
        if (_tiles.Remove(s, out var t))
        {
            TileHost.Children.Remove(t);
            if (_focused == t) _focused = null;
        }
        RenderAgents();
        RenderProjects();
        Layout();
        RenderUsage();
    }

    private void ToggleFocus(TerminalTile t)
    {
        _focused = _focused == t ? null : t;
        foreach (var x in _tiles.Values) x.SetFocused(x == _focused);
        Layout();
        RenderAgents();
        t.FocusTerminal();
    }

    /// <summary>
    /// Arruma os blocos do projeto aberto: o orquestrador numa coluna à esquerda (altura toda) e os
    /// trabalhadores em grade à direita. Fechados que nunca rodaram não ocupam espaço. Com um
    /// bloco ampliado, só ele aparece.
    /// </summary>
    private string _layoutSig = "";

    private void Layout(bool force = false)
    {
        // só refaz quando muda quem aparece (os hooks chegam a toda hora)
        var showing = _project is null ? new List<TerminalTile>() :
            _hub.Of(_project).Where(s => _tiles.ContainsKey(s) && (s.Running || s.State == AgentState.Starting)).Select(s => _tiles[s]).ToList();
        if (_focused is not null && !showing.Contains(_focused)) _focused = null;
        string sig = (_project?.Id ?? "-") + "|" + (_focused?.Session.Info.Id ?? "") + "|" + string.Join(",", showing.Select(t => t.Session.Info.Id))
                     + "|" + (_project is null ? 0 : _hub.Of(_project).Count());
        if (!force && sig == _layoutSig) return;
        _layoutSig = sig;

        TileHost.RowDefinitions.Clear();
        TileHost.ColumnDefinitions.Clear();
        foreach (var t in _tiles.Values) if (!showing.Contains(t)) t.Visibility = Visibility.Collapsed;

        if (_project is null)
        {
            ShowEmpty("Nenhum projeto aberto", "Abra uma pasta para começar. Cada projeto tem um orquestrador, que entende o pedido e distribui o trabalho para outros Claudes, cada um no seu terminal.",
                ("Abrir projeto", true, () => NewProject_Click(this, new RoutedEventArgs())));
            return;
        }

        var all = _hub.Of(_project).Where(s => _tiles.ContainsKey(s)).ToList();
        // mostra quem está rodando ou abrindo; os fechados ficam na lateral
        var shown = showing;
        if (_focused is not null) foreach (var t in shown) if (t != _focused) t.Visibility = Visibility.Collapsed;

        if (shown.Count == 0)
        {
            var o = _hub.OrchestratorOf(_project);
            ShowEmpty(_project.Name, all.Count == 0
                    ? "Comece pelo orquestrador: diga a ele o que você quer e ele cria os trabalhadores. Ou abra um trabalhador direto com uma tarefa sua."
                    : "Nenhum Claude aberto agora. Retome o orquestrador ou clique num Claude na lateral.",
                (o is { Info.Started: true } ? "Retomar orquestrador" : "Iniciar orquestrador", true, () => Orchestrator_Click(this, new RoutedEventArgs())),
                ("Novo trabalhador", false, () => NewWorker_Click(this, new RoutedEventArgs())));
            return;
        }
        Empty.Visibility = Visibility.Collapsed;

        if (_focused is not null)
        {
            _focused.Visibility = Visibility.Visible;
            Grid.SetRow(_focused, 0); Grid.SetColumn(_focused, 0);
            Grid.SetRowSpan(_focused, 1); Grid.SetColumnSpan(_focused, 1);
            return;
        }

        var orq = shown.FirstOrDefault(t => t.Session.Info.Orchestrator);
        var workers = shown.Where(t => t != orq).ToList();
        int n = workers.Count;
        int rows = n <= 1 ? 1 : n <= 4 ? 2 : 3;
        int cols = n == 0 ? 0 : (int)Math.Ceiling(n / (double)rows);
        int offset = orq is null ? 0 : 1;

        for (int r = 0; r < Math.Max(rows, 1); r++) TileHost.RowDefinitions.Add(new RowDefinition());
        if (orq is not null) TileHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(n == 0 ? 1 : Math.Max(1, cols * 0.85), GridUnitType.Star) });
        for (int c = 0; c < cols; c++) TileHost.ColumnDefinitions.Add(new ColumnDefinition());

        if (orq is not null)
        {
            orq.Visibility = Visibility.Visible;
            Grid.SetRow(orq, 0); Grid.SetColumn(orq, 0);
            Grid.SetRowSpan(orq, Math.Max(rows, 1)); Grid.SetColumnSpan(orq, 1);
        }
        for (int i = 0; i < n; i++)
        {
            var t = workers[i];
            t.Visibility = Visibility.Visible;
            Grid.SetColumn(t, offset + i / rows);
            Grid.SetRow(t, i % rows);
            Grid.SetRowSpan(t, 1); Grid.SetColumnSpan(t, 1);
            // a última coluna pode ficar com menos blocos: o último ocupa o resto da altura
            if (i == n - 1 && (i % rows) < rows - 1) Grid.SetRowSpan(t, rows - (i % rows));
        }
    }

    private void ShowEmpty(string title, string text, params (string label, bool primary, Action click)[] buttons)
    {
        Empty.Visibility = Visibility.Visible;
        EmptyTitle.Text = title;
        EmptyText.Text = text;
        EmptyButtons.Children.Clear();
        foreach (var (label, primary, click) in buttons)
        {
            var b = new Button { Style = Sty(primary ? "PrimaryButton" : "SoftButton"), Content = label, Margin = new Thickness(4, 0, 4, 0) };
            b.Click += (_, _) => click();
            EmptyButtons.Children.Add(b);
        }
    }

    private void PopOut(TerminalTile t)
    {
        var s = t.Session;
        if (!s.Info.Started) { Toast("Este Claude ainda não tem conversa para abrir."); return; }
        string? exe = AgentSession.ClaudeExe();
        if (exe is null) return;
        string cwd = s.Info.Cwd is { } c && Directory.Exists(c) ? c : s.Project.Folder;
        void open()
        {
            string ps = $"Set-Location -LiteralPath '{cwd.Replace("'", "''")}'; & '{exe.Replace("'", "''")}' --resume {s.Info.SessionId}";
            try
            {
                Process.Start(new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoExit", "-Command", ps }, UseShellExecute = true, WorkingDirectory = cwd });
            }
            catch (Exception ex) { Toast(ex.Message); }
        }
        if (!s.Running) { open(); return; }
        // fecha aqui antes: a mesma conversa aberta em dois lugares se embaralha
        void gone(AgentSession x) { x.Exited -= gone; Dispatcher.BeginInvoke(open); }
        s.Exited += gone;
        s.Stop();
    }

    // ---------------- botões da barra do projeto ----------------

    private void Orchestrator_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        var o = _hub.EnsureOrchestrator(_project);
        if (o.Running)
        {
            if (_tiles.TryGetValue(o, out var t)) t.FocusTerminal();
            return;
        }
        if (o.Info.Started) { if (_hub.Launch(o) is { } err) Toast(err); return; }
        AskGoal(_project);
    }

    /// <summary>Primeira vez do orquestrador: pergunta o objetivo (opcional) e já manda.</summary>
    private void AskGoal(ProjectInfo p)
    {
        var box = MultiLine("", 110);
        var content = new StackPanel();
        content.Children.Add(Text("O que você quer fazer neste projeto? Ele vai entender, planejar e criar os trabalhadores. Pode deixar em branco e conversar no terminal.", true));
        content.Children.Add(Gap(10));
        content.Children.Add(box);
        Popup? sheet = null;
        var go = Primary("Iniciar orquestrador", () =>
        {
            sheet!.IsOpen = false;
            var o = _hub.EnsureOrchestrator(p);
            if (_hub.Launch(o, box.Text.Trim().Length > 0 ? box.Text.Trim() : null) is { } err) Toast(err);
        });
        sheet = Sheet("Orquestrador · " + p.Name, content, 520, go);
        box.Focus();
    }

    private void NewWorker_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        var p = _project;
        bool git = Guide.IsGitRepo(p.Folder);
        var name = new TextBox { Text = "" };
        var task = MultiLine("", 120);
        string iso = git && p.IsolationPref == "worktree" ? "worktree" : "compartilhada";
        string model = "";
        var content = new StackPanel();
        content.Children.Add(Label("Nome"));
        content.Children.Add(name);
        content.Children.Add(Label("Tarefa (opcional)"));
        content.Children.Add(task);
        content.Children.Add(Label("Onde trabalha"));
        if (git)
            content.Children.Add(Chips(new[] { ("compartilhada", "Pasta do projeto"), ("worktree", "Worktree (cópia isolada)") }, () => iso, v => iso = v));
        else
            content.Children.Add(Text("Pasta do projeto (a pasta não é um repositório git, então não dá para isolar em worktree).", false));
        content.Children.Add(Label("Modelo"));
        content.Children.Add(Chips(Models, () => model, v => model = v));
        Popup? sheet = null;
        var go = Primary("Abrir trabalhador", () =>
        {
            sheet!.IsOpen = false;
            var info = new AgentInfo
            {
                Name = Hub.UniqueName(p, name.Text.Trim().Length > 0 ? name.Text : "trabalhador"),
                Isolation = iso,
                Task = task.Text.Trim().Length > 0 ? task.Text.Trim() : null,
                Model = model.Length > 0 ? model : null,
            };
            var s = _hub.AddAgent(p, info);
            EnsureTile(s);
            if (_hub.Launch(s, info.Task) is { } err) Toast(err);
            RenderAgents();
        });
        sheet = Sheet("Novo trabalhador", content, 520, go);
        name.Focus();
    }

    private void Guide_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        var p = _project;
        var box = MultiLine(p.Guide, 190);
        string pref = p.IsolationPref;
        var content = new StackPanel();
        content.Children.Add(Text("Tudo o que o orquestrador deve saber deste projeto: o que é, regras, o que não mexer, como testar, preferências. Vai junto no prompt dele (além do CLAUDE.md da pasta). Vale na próxima vez que ele for iniciado.", true));
        content.Children.Add(Gap(10));
        content.Children.Add(box);
        content.Children.Add(Label("Preferência de isolamento dos trabalhadores"));
        content.Children.Add(Chips(new[] { ("auto", "Ele decide (pontuação)"), ("worktree", "Prefiro worktree"), ("compartilhada", "Prefiro a pasta") }, () => pref, v => pref = v));
        content.Children.Add(Text(Guide.IsGitRepo(p.Folder)
            ? "No modo automático ele soma pontos: mesmos arquivos que outro trabalhador, tarefa grande ou arriscada contam para worktree; tarefa só de leitura, pequena ou que precisa de node_modules/.env contam para a pasta."
            : "Esta pasta não é git: todos trabalham na pasta do projeto.", false));
        Popup? sheet = null;
        var save = Primary("Salvar guia", () =>
        {
            p.Guide = box.Text;
            p.IsolationPref = pref;
            Config.Save();
            sheet!.IsOpen = false;
        });
        sheet = Sheet("Guia de contexto · " + p.Name, content, 600, save);
        box.Focus();
    }

    private void ProjectMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        var p = _project;
        var m = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        m.Items.Add(Item("Abrir a pasta no Explorer", "Folder", () => Shell("explorer.exe", Quote(p.Folder))));
        m.Items.Add(Item("PowerShell nesta pasta", "Terminal", () =>
        {
            try { Process.Start(new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoExit" }, UseShellExecute = true, WorkingDirectory = p.Folder }); } catch { }
        }));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Fechar todos os Claudes do projeto", "Power", () => { foreach (var s in _hub.Of(p)) s.Stop(); }));
        m.Items.Add(Item("Remover projeto da lista", "Trash", () => RemoveProject(p)));
        m.IsOpen = true;
    }

    // ---------------- novo projeto ----------------

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        var search = new TextBox();
        var list = new StackPanel();
        string? selected = null;
        var goal = MultiLine("", 70);
        var startOrq = new CheckBox { Content = "Já abrir o orquestrador", IsChecked = true, Margin = new Thickness(0, 10, 0, 0) };
        Popup? sheet = null;

        void open(string folder)
        {
            sheet!.IsOpen = false;
            var p = _hub.OpenProject(folder);
            Select(p);
            if (startOrq.IsChecked == true && _hub.OrchestratorOf(p) is not { Running: true })
            {
                var o = _hub.EnsureOrchestrator(p);
                if (_hub.Launch(o, o.Info.Started ? null : (goal.Text.Trim().Length > 0 ? goal.Text.Trim() : null)) is { } err) Toast(err);
            }
        }

        List<string> folders()
        {
            var known = S.Projects.OrderByDescending(x => x.LastUsed).Select(x => x.Folder).ToList();
            try
            {
                if (Directory.Exists(S.BaseFolder))
                    known.AddRange(new DirectoryInfo(S.BaseFolder).GetDirectories()
                        .Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !d.Name.StartsWith('.'))
                        .OrderByDescending(d => d.LastWriteTime).Select(d => d.FullName));
            }
            catch { }
            return known.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        var all = folders();

        void fill()
        {
            list.Children.Clear();
            string q = search.Text.Trim();
            foreach (var f in all.Where(f => q.Length == 0 || f.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(40))
            {
                bool known = S.Projects.Any(x => string.Equals(x.Folder, f, StringComparison.OrdinalIgnoreCase));
                var dp = new DockPanel();
                if (known)
                {
                    var tag = new TextBlock { Text = "projeto", FontSize = Theme.TextCaption, Foreground = Res("AccentSoft"), VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(tag, Dock.Right);
                    dp.Children.Add(tag);
                }
                var texts = new StackPanel();
                texts.Children.Add(new TextBlock { Text = Path.GetFileName(f), FontWeight = FontWeights.SemiBold });
                texts.Children.Add(new TextBlock { Text = f, FontSize = Theme.TextCaption, Foreground = Res("InkFaint"), TextTrimming = TextTrimming.CharacterEllipsis });
                dp.Children.Add(texts);
                var row = new Button { Style = Sty("RowButton"), Content = dp, Background = f == selected ? Res("Selected") : Brushes.Transparent };
                row.Click += (_, _) => { selected = f; fill(); };
                row.MouseDoubleClick += (_, _) => open(f);
                list.Children.Add(row);
            }
            if (list.Children.Count == 0)
                list.Children.Add(Text(q.Length > 0 ? "Nada com esse nome." : $"Nenhuma pasta em {S.BaseFolder}.", false));
        }
        search.TextChanged += (_, _) => fill();
        search.KeyDown += (_, k) =>
        {
            if (k.Key == Key.Enter)
            {
                string q = search.Text.Trim();
                var first = selected ?? all.FirstOrDefault(f => q.Length == 0 || f.Contains(q, StringComparison.OrdinalIgnoreCase));
                if (first is not null) open(first);
            }
        };
        fill();

        var browse = new Button { Style = Sty("HubButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        browse.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Glyph("Folder", 15, new Thickness(0, 0, 8, 0)), new TextBlock { Text = "Procurar outra pasta…" } } };
        browse.Click += (_, _) =>
        {
            sheet!.StaysOpen = true;
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Pasta do projeto", InitialDirectory = Directory.Exists(S.BaseFolder) ? S.BaseFolder : null };
            bool ok = dlg.ShowDialog(this) == true;
            sheet.StaysOpen = false;
            if (ok) open(dlg.FolderName);
        };

        var content = new StackPanel();
        content.Children.Add(search);
        content.Children.Add(Gap(6));
        content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        content.Children.Add(browse);
        content.Children.Add(Label("Objetivo para o orquestrador (opcional)"));
        content.Children.Add(goal);
        content.Children.Add(startOrq);

        var go = Primary("Abrir projeto", () =>
        {
            string q = search.Text.Trim();
            var f = selected ?? all.FirstOrDefault(x => q.Length == 0 || x.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (f is not null) open(f);
        });
        sheet = Sheet("Abrir projeto", content, 520, go);
        search.Focus();
    }

    // ---------------- aprovação ----------------

    private void ShowApproval(Hub.ApprovalRequest r)
    {
        var box = new Border
        {
            CornerRadius = new CornerRadius(Theme.RadiusSurface), BorderThickness = new Thickness(1), Margin = new Thickness(4, 0, 4, 8), Padding = new Thickness(Theme.Space3, Theme.Space2, Theme.Space2, Theme.Space2),
            BorderBrush = Res("WarnLine"), Background = Res("WarnBg"),
        };
        var dp = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        void answer(bool yes) { r.Answer.TrySetResult(yes); Approvals.Children.Remove(box); }
        buttons.Children.Add(Primary("Permitir", () => answer(true)));
        var no = new Button { Style = Sty("SoftButton"), Content = "Agora não", Margin = new Thickness(6, 0, 0, 0) };
        no.Click += (_, _) => answer(false);
        buttons.Children.Add(no);
        DockPanel.SetDock(buttons, Dock.Right);
        dp.Children.Add(buttons);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        texts.Children.Add(new TextBlock { Text = $"{r.Project.Name}: o orquestrador quer abrir mais um trabalhador, \"{r.Name}\" ({(r.Isolation == "worktree" ? "worktree" : "pasta do projeto")})", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        texts.Children.Add(new TextBlock { Text = r.Task.Length > 240 ? r.Task[..240] + "…" : r.Task, Foreground = Res("InkSoft"), FontSize = Theme.TextSmall, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        dp.Children.Add(texts);
        box.Child = dp;
        Approvals.Children.Add(box);
        r.Answer.Task.ContinueWith(_ => Dispatcher.BeginInvoke(() => Approvals.Children.Remove(box)));
        if (_project != r.Project) Select(r.Project);
        if (IsVisible && WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        FlashTaskbar($"{r.Project.Name}: o orquestrador pede para abrir mais um trabalhador. Clique para responder.");
    }

    /// <summary>Pisca na barra de tarefas; em segundo plano (janela escondida), mostra um balão na bandeja.</summary>
    private void FlashTaskbar(string hint)
    {
        if (!IsVisible)
        {
            _tray?.Balloon("Cyl Code Hub", hint, ShowFromTray);
            return;
        }
        try
        {
            var info = new FLASHWINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FLASHWINFO>(), hwnd = new WindowInteropHelper(this).Handle, dwFlags = 3 | 12, uCount = 5 };
            FlashWindowEx(ref info);
        }
        catch { }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags, uCount, dwTimeout; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO info);

    // ---------------- configurações ----------------

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var s = S;
        var baseBox = new TextBox { Text = s.BaseFolder };
        var content = new StackPanel();
        content.Children.Add(Label("Pasta base dos projetos"));
        content.Children.Add(baseBox);
        content.Children.Add(Label("Modelo do orquestrador"));
        content.Children.Add(Chips(Models, () => s.OrchestratorModel, v => s.OrchestratorModel = v));
        content.Children.Add(Label("Modelo dos trabalhadores"));
        content.Children.Add(Chips(Models, () => s.WorkerModel, v => s.WorkerModel = v));
        content.Children.Add(Label("Permissões dos trabalhadores"));
        content.Children.Add(Chips(Permissions, () => s.WorkerPermission, v => s.WorkerPermission = v));
        content.Children.Add(Label("Permissões do orquestrador"));
        content.Children.Add(Chips(Permissions, () => s.OrchestratorPermission, v => s.OrchestratorPermission = v));
        content.Children.Add(Label("Limites"));
        content.Children.Add(Stepper("O orquestrador abre sem perguntar até", "trabalhador(es)", () => s.AutoLimit, v => s.AutoLimit = v, 0, 10));
        content.Children.Add(Stepper("No máximo", "Claudes abertos ao mesmo tempo (cada um usa 150 a 250 MB)", () => s.MaxRunning, v => s.MaxRunning = v, 1, 16));
        content.Children.Add(Stepper("Fonte do terminal", "pt", () => s.FontSize, v => s.FontSize = v, 9, 20));
        content.Children.Add(Label("Ao fechar a janela (X)"));
        content.Children.Add(Chips(CloseOptions, () => s.CloseAction is CloseActions.Background or CloseActions.Exit ? s.CloseAction : CloseActions.Ask, v => s.CloseAction = v));
        content.Children.Add(Text("Em segundo plano, a janela some e os Claudes continuam rodando; o Hub fica na bandeja, perto do relógio (clique duplo abre, o menu tem \"Sair\").", false));
        var notify = new CheckBox { Content = "Avisar o orquestrador sozinho quando um trabalhador terminar", IsChecked = s.NotifyOrchestrator, Margin = new Thickness(0, 12, 0, 0) };
        notify.Click += (_, _) => s.NotifyOrchestrator = notify.IsChecked == true;
        content.Children.Add(notify);
        content.Children.Add(Text("Modelo, permissões e fonte valem para os próximos Claudes abertos.", false));
        Popup? sheet = null;
        var save = Primary("Salvar", () =>
        {
            s.BaseFolder = baseBox.Text.Trim().Length > 0 ? baseBox.Text.Trim() : @"D:\Projetos";
            Config.Save();
            sheet!.IsOpen = false;
        });
        sheet = Sheet("Configurações", content, 560, save);
        sheet.Closed += (_, _) => Config.Save();
    }

    private static readonly (string, string)[] Models = { ("", "Padrão"), ("fable", "Fable"), ("opus", "Opus"), ("sonnet", "Sonnet"), ("haiku", "Haiku") };
    private static readonly (string, string)[] CloseOptions = { (CloseActions.Ask, "Perguntar"), (CloseActions.Background, "Minimizar para segundo plano"), (CloseActions.Exit, "Fechar o programa") };
    private static readonly (string, string)[] Permissions ={ ("", "Padrão"), ("manual", "Perguntar tudo"), ("acceptEdits", "Aceitar edições"), ("auto", "Auto"), ("plan", "Planejar") };

    // ---------------- peças da interface ----------------

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private static Style Sty(string key) => (Style)Application.Current.FindResource(key);
    private static string Quote(string s) => "\"" + s + "\"";

    private static void Shell(string exe, string args)
    {
        try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }); } catch { }
    }

    /// <summary>Ícone de traço do design system (Theme/Icons.xaml) pelo nome.</summary>
    private static LineIcon Glyph(string name, double size, Thickness? margin = null)
    {
        var i = LineIcon.Of(name, size);
        if (margin is { } m) i.Margin = m;
        return i;
    }

    private static MenuItem Item(string header, string icon, Action click)
    {
        var i = new MenuItem { Header = header, Icon = LineIcon.Of(icon, 15) };
        i.Click += (_, _) => click();
        return i;
    }

    private static TextBlock Label(string text) => new() { Text = text, Style = Sty("Label") };
    private static FrameworkElement Gap(double h) => new Border { Height = h };

    private static TextBlock Text(string text, bool strong) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Res(strong ? "InkSoft" : "InkFaint"), FontSize = strong ? Theme.TextBody : Theme.TextSmall,
        Margin = new Thickness(0, strong ? 0 : 6, 0, 0),
    };

    private static TextBox MultiLine(string text, double height) => new()
    {
        Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = height,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
    };

    private static Button Primary(string label, Action click)
    {
        var b = new Button { Style = Sty("PrimaryButton"), Content = label };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Botões em linha onde um fica marcado (modelo, permissão, isolamento).</summary>
    private static WrapPanel Chips((string value, string label)[] options, Func<string> get, Action<string> set)
    {
        var panel = new WrapPanel();
        void render()
        {
            panel.Children.Clear();
            foreach (var (value, label) in options)
            {
                bool on = get() == value;
                var b = new Button
                {
                    Style = Sty("HubButton"), Content = label, Height = 28, Margin = new Thickness(0, 0, 6, 6),
                    Background = on ? Res("Selected") : Res("Track"),
                    Foreground = on ? Res("Ink") : Res("InkSoft"),
                };
                b.Click += (_, _) => { set(value); render(); };
                panel.Children.Add(b);
            }
        }
        render();
        return panel;
    }

    private static FrameworkElement Stepper(string before, string after, Func<int> get, Action<int> set, int min, int max)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
        var value = new TextBlock { Text = get().ToString(), FontWeight = FontWeights.SemiBold, MinWidth = 22, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Button small(string icon, int delta)
        {
            var b = new Button { Style = Sty("HubButton"), Height = 26, MinWidth = 26, Padding = new Thickness(5, 0, 5, 0), Background = Res("Track"), Content = Glyph(icon, 13) };
            b.Click += (_, _) => { int v = Math.Clamp(get() + delta, min, max); set(v); value.Text = v.ToString(); };
            return b;
        }
        row.Children.Add(new TextBlock { Text = before, Foreground = Res("InkSoft"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(small("Minus", -1));
        row.Children.Add(value);
        row.Children.Add(small("Plus", +1));
        row.Children.Add(new TextBlock { Text = after, Foreground = Res("InkSoft"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
        return row;
    }

    /// <summary>
    /// Painel de vidro no centro da janela (é uma janela à parte, então fica por cima dos
    /// terminais). Fecha ao clicar fora ou no Esc.
    /// </summary>
    private Popup Sheet(string title, UIElement content, double width, Button? action)
    {
        var root = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var x = new Button { Style = Sty("SmallButton"), ToolTip = "Fechar", Content = Glyph("X", 15) };
        DockPanel.SetDock(x, Dock.Right);
        head.Children.Add(x);
        head.Children.Add(new TextBlock { Text = title, FontSize = Theme.TextTitle, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(head);
        root.Children.Add(content);
        if (action is not null)
        {
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            bar.Children.Add(action);
            root.Children.Add(bar);
        }
        var border = new Border
        {
            Width = width, Background = Res("GlassStrong"), BorderBrush = Res("Edge"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Theme.RadiusSurface), Padding = new Thickness(Theme.Space4),
            Child = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(300, ActualHeight - 120) },
        };
        border.SetValue(TextElement.ForegroundProperty, Res("Ink"));
        border.SetValue(TextElement.FontFamilyProperty, Theme.UiFont);
        border.SetValue(TextElement.FontSizeProperty, Theme.TextBody);
        var popup = new Popup
        {
            Child = border, AllowsTransparency = true, StaysOpen = false, PopupAnimation = PopupAnimation.Fade,
            PlacementTarget = this, Placement = PlacementMode.Center,
        };
        x.Click += (_, _) => popup.IsOpen = false;
        border.KeyDown += (_, k) => { if (k.Key == Key.Escape) popup.IsOpen = false; };
        popup.Closed += (_, _) => { popup.Child = null; Native.TrimMemory(); };
        popup.IsOpen = true;
        return popup;
    }

    private void Confirm(string text, string action, Action yes)
    {
        Popup? sheet = null;
        var b = Primary(action, () => { sheet!.IsOpen = false; yes(); });
        sheet = Sheet("Confirmar", Text(text, true), 420, b);
    }

    private void Toast(string text) => Sheet("Aviso", Text(text, true), 420, null);
}
