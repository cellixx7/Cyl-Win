using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using EasyWindowsTerminalControl;
using Ellipse = System.Windows.Shapes.Ellipse;
using Microsoft.Terminal.Wpf;

namespace CylCodeHub;

/// <summary>
/// Um bloco com o terminal de um Claude: cabeçalho de vidro (estado, nome, o que está fazendo,
/// botões) e o terminal de verdade (o mesmo motor do Windows Terminal). Parado, mostra um cartão
/// com "Retomar". O controle do terminal só é criado quando o Claude é iniciado e é descartado
/// quando ele fecha, para não segurar memória.
/// </summary>
internal sealed class TerminalTile : Border
{
    public AgentSession Session { get; }
    public event Action<TerminalTile>? FocusRequested, ResumeRequested, CloseRequested, RemoveRequested, PopOutRequested;

    private readonly Ellipse _dot = new() { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { FontWeight = FontWeights.SemiBold, FontSize = Theme.TextBody, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _activity = new() { FontSize = Theme.TextSmall, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 8, 0) };
    private readonly TextBlock _badge = new() { FontSize = Theme.TextCaption, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Grid _body = new();
    private readonly Button _focusBtn;
    private EasyTerminalControl? _term;
    private (TermPTY term, string cmd, string cwd)? _pending;
    private readonly SolidColorBrush _edge = new(Theme.Color("Line"));
    private bool _focused;

    public TerminalTile(AgentSession session)
    {
        Session = session;
        CornerRadius = new CornerRadius(Theme.RadiusSurface);
        BorderThickness = new Thickness(1);
        BorderBrush = _edge;
        Background = Theme.Brush("TermBg");
        Margin = new Thickness(4);
        ClipToBounds = true;

        var head = new DockPanel { Height = 34, Margin = new Thickness(10, 0, 4, 0), LastChildFill = true, Background = Brushes.Transparent };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _focusBtn = IconButton("Expand", "Ampliar este bloco (duplo clique no cabeçalho também)", () => FocusRequested?.Invoke(this));
        buttons.Children.Add(IconButton("Clipe", "Anexar arquivos ou imagens (escreve os caminhos no terminal; Ctrl+V com um print e arrastar arquivos também funcionam)", PickFiles));
        buttons.Children.Add(_focusBtn);
        buttons.Children.Add(IconButton("External", "Abrir esta conversa no PowerShell (sai do Hub)", () => PopOutRequested?.Invoke(this)));
        buttons.Children.Add(IconButton("Power", "Fechar o Claude (a conversa fica salva)", () => CloseRequested?.Invoke(this)));
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (session.Info.Orchestrator)
            left.Children.Add(new System.Windows.Shapes.Path
            {
                Data = (Geometry)Application.Current.FindResource("CrabGeometry"), Fill = (Brush)Application.Current.FindResource("Crab"),
                Width = 16, Height = 10, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true,
            });
        left.Children.Add(_dot);
        _name.Margin = new Thickness(8, 0, 0, 0);
        left.Children.Add(_name);
        left.Children.Add(_badge);
        DockPanel.SetDock(left, Dock.Left);
        head.Children.Add(left);
        head.Children.Add(_activity);
        head.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) FocusRequested?.Invoke(this); };

        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        _body.Margin = new Thickness(6, 0, 6, 6);
        root.Children.Add(_body);
        Child = root;

        _activity.Foreground = (Brush)Application.Current.FindResource("InkSoft");
        _badge.Foreground = (Brush)Application.Current.FindResource("InkFaint");
        _name.Foreground = (Brush)Application.Current.FindResource("Ink");

        // borda com fade de 0,3 s no hover
        MouseEnter += (_, _) => Fade(true);
        MouseLeave += (_, _) => Fade(false);
        IsVisibleChanged += (_, _) => { if (IsVisible) StartPending(); };

        // arrastar arquivos ou imagens sobre o cabeçalho (sobre o terminal quem recebe é a janela nativa: WM_DROPFILES)
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            e.Effects = _term is not null && (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap) || e.Data.GetDataPresent("PNG"))
                ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            e.Handled = true;
            if (_term is not null && Attachments.FromDrop(e.Data) is { } text) Insert(text);
        };

        Refresh();
    }

    public void SetFocused(bool focused)
    {
        _focused = focused;
        Fade(IsMouseOver);
        ((LineIcon)_focusBtn.Content).Data = LineIcon.Geometry(focused ? "Grid" : "Expand");
        _focusBtn.ToolTip = focused ? "Voltar para a grade" : "Ampliar este bloco (duplo clique no cabeçalho também)";
    }

    /// <summary>Borda do bloco: linha 10%, 14% no hover, roxa quando ampliado (fade de 300 ms).</summary>
    private void Fade(bool hover)
    {
        var to = Theme.Color(_focused ? (hover ? "Accent" : "AccentLine") : (hover ? "LineStrong" : "Line"));
        _edge.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, Theme.Slow));
    }

    private static Button IconButton(string icon, string tip, Action click)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource("SmallButton"),
            Content = LineIcon.Of(icon, 15),
            ToolTip = tip,
        };
        b.Click += (_, _) => click();
        return b;
    }

    // ---------------- estado ----------------

    public static Brush StateBrush(AgentState s) => (Brush)Application.Current.FindResource(s switch
    {
        AgentState.Working or AgentState.Starting => "Accent",
        AgentState.NeedsYou => "Warm",
        AgentState.Done => "Good",
        AgentState.Idle => "Good",
        _ => "InkFaint",
    });

    public void Refresh()
    {
        var s = Session;
        _dot.Fill = StateBrush(s.State);
        _name.Text = s.Info.Orchestrator ? "Orquestrador" : s.Info.Name;
        _badge.Text = s.Info.Orchestrator ? "" : (s.Info.Isolation == "worktree" ? "worktree" : "pasta compartilhada");
        _activity.Text = s.State == AgentState.Stopped ? Hub.StateText(s.State) : s.Activity;
        _activity.Foreground = (Brush)Application.Current.FindResource(s.State == AgentState.NeedsYou ? "Warm" : "InkSoft");

        // pulsar o ponto enquanto trabalha
        if (s.State is AgentState.Working or AgentState.Starting)
        {
            if (_dot.Tag is not "pulse")
            {
                _dot.Tag = "pulse";
                _dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            }
        }
        else if (_dot.Tag is "pulse")
        {
            _dot.Tag = null;
            _dot.BeginAnimation(OpacityProperty, null);
        }

        if (!s.Running && _term is null && _pending is null) ShowStopped();
    }

    // ---------------- terminal ----------------

    public void Launch(HubServer server, Settings settings, string? firstPrompt)
    {
        try
        {
            _pending = Session.Prepare(server, settings, firstPrompt);
        }
        catch (Exception ex)
        {
            ShowStopped(ex.Message);
            return;
        }
        _body.Children.Clear();
        _body.Children.Add(Center(new TextBlock { Text = "Abrindo o Claude Code…", Foreground = (Brush)Application.Current.FindResource("InkSoft") }));
        if (IsVisible) StartPending();
    }

    /// <summary>Cria o controle do terminal (só com o bloco visível, para ele nascer no tamanho certo).</summary>
    private void StartPending()
    {
        if (_pending is not { } p) return;
        _pending = null;
        var s = Config.Current;
        var term = new EasyTerminalControl
        {
            StartupCommandLine = p.cmd,
            WorkingDirectory = p.cwd,
            FontFamilyWhenSettingTheme = Theme.TerminalFont,
            FontSizeWhenSettingTheme = s.FontSize,
            Theme = TermTheme(),
            IsCursorVisible = true,
            // já é o padrão (conferido na 1.0.38), mas explícito: com true a biblioteca guarda toda a saída num StringBuilder sem limite
            LogConPTYOutput = false,
        };
        // o TermPTY é nosso: o controle inicia o processo nele quando carregar
        term.ConPTYTerm = p.term;
        _term = term;
        _ptyTerm = p.term;
        _body.Children.Clear();
        _body.Children.Add(term);
        Session.Exited += OnExited;
        Session.TerminalCreated(p.term);
    }

    private EasyWindowsTerminalControl.TermPTY? _ptyTerm;

    private void OnExited(AgentSession s)
    {
        Dispatcher.BeginInvoke(() =>
        {
            s.Exited -= OnExited;
            if (_term is { } t)
            {
                try { t.DisconnectConPTYTerm(); } catch { }
                _body.Children.Clear();
                _term = null;
                _termHwnd = IntPtr.Zero;
            }
            // solta o conhost.exe e os pipes do pseudoconsole (senão ficam vivos até o Hub fechar)
            AgentSession.ReleaseTerm(_ptyTerm);
            _ptyTerm = null;
            ShowStopped();
            Native.TrimMemory();
        });
    }

    public void FocusTerminal()
    {
        if (_term is { } t) { t.Focus(); Keyboard.Focus(t); }
    }

    // ---------------- anexos ----------------

    private IntPtr _termHwnd;

    /// <summary>A janela nativa do terminal (o HwndHost dentro do controle), achada uma vez.</summary>
    private IntPtr TerminalHwnd()
    {
        if (_term is null) return IntPtr.Zero;
        if (_termHwnd != IntPtr.Zero) return _termHwnd;
        var host = FindHost(_term);
        if (host is null || host.Handle == IntPtr.Zero) return IntPtr.Zero;
        _termHwnd = host.Handle;
        Attachments.AcceptFiles(_termHwnd);
        return _termHwnd;
    }

    private static System.Windows.Interop.HwndHost? FindHost(DependencyObject d)
    {
        if (d is System.Windows.Interop.HwndHost h) return h;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindHost(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    /// <summary>A mensagem (tecla, arquivo solto) é da janela do terminal deste bloco?</summary>
    public bool OwnsWindow(IntPtr hwnd)
    {
        var h = TerminalHwnd();
        return h != IntPtr.Zero && (hwnd == h || Attachments.IsChild(h, hwnd));
    }

    /// <summary>Ctrl+V: arquivos copiados, print ou texto.</summary>
    public void PasteFromClipboard()
    {
        if (Attachments.FromClipboard() is { } c) Insert(c.text);
    }

    public void InsertPaths(IEnumerable<string> paths) => Insert(Attachments.Quote(paths));

    /// <summary>Botão de clipe: escolher um ou mais arquivos e escrever os caminhos no terminal.</summary>
    private void PickFiles()
    {
        if (_term is null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Anexar arquivos para o Claude",
            Multiselect = true,
            Filter = "Todos os arquivos|*.*|Imagens|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp|Documentos|*.pdf;*.txt;*.md;*.csv;*.json",
            InitialDirectory = Session.Info.Cwd is { Length: > 0 } cwd && System.IO.Directory.Exists(cwd) ? cwd : "",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true && dlg.FileNames.Length > 0) InsertPaths(dlg.FileNames);
        FocusTerminal();
    }

    /// <summary>
    /// Escreve o texto na entrada do Claude, sem Enter. O conhost do Windows 10 descartava as marcas
    /// de colagem (bracketed paste, conferido no autoteste) e cada \r chegava como Enter, enviando a
    /// mensagem pela metade: as quebras vão como \n (Ctrl+J), nova linha no Claude Code (testado também
    /// com o OpenConsole).
    /// </summary>
    public void Insert(string text)
    {
        var term = Session.Term;
        if (term is null || text.Length == 0) return;
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        try { term.WriteToTerm(text); }
        catch (Exception ex) { App.LogError("anexo (escrever)", ex, brief: true); }
        FocusTerminal();
    }

    private void ShowStopped(string? error = null)
    {
        _body.Children.Clear();
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 };
        panel.Children.Add(new TextBlock
        {
            Text = error ?? (Session.Info.Started ? "Este Claude está fechado. A conversa continua salva." : "Ainda não iniciado."),
            Foreground = (Brush)Application.Current.FindResource(error is null ? "InkSoft" : "Warm"),
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 12),
        });
        if (!string.IsNullOrWhiteSpace(Session.Info.Task))
            panel.Children.Add(new TextBlock
            {
                Text = "Tarefa: " + (Session.Info.Task.Length > 220 ? Session.Info.Task[..220] + "…" : Session.Info.Task),
                Foreground = (Brush)Application.Current.FindResource("InkFaint"), FontSize = Theme.TextSmall,
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 12),
            });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var resume = new Button { Style = (Style)Application.Current.FindResource("PrimaryButton"), Content = Session.Info.Started ? "Retomar" : "Iniciar" };
        resume.Click += (_, _) => ResumeRequested?.Invoke(this);
        row.Children.Add(resume);
        if (!Session.Info.Orchestrator)
        {
            var remove = new Button { Style = (Style)Application.Current.FindResource("SoftButton"), Content = "Remover do projeto", Margin = new Thickness(8, 0, 0, 0) };
            remove.Click += (_, _) => RemoveRequested?.Invoke(this);
            row.Children.Add(remove);
        }
        panel.Children.Add(row);
        _body.Children.Add(panel);
    }

    private static FrameworkElement Center(FrameworkElement e)
    {
        e.HorizontalAlignment = HorizontalAlignment.Center;
        e.VerticalAlignment = VerticalAlignment.Center;
        return e;
    }

    /// <summary>Cor de token (Tokens.xaml) no formato do terminal (0x00BBGGRR).</summary>
    private static uint C(string key) { var c = Theme.Color(key); return (uint)(c.B << 16 | c.G << 8 | c.R); }

    /// <summary>Esquema do terminal: obsidiana com roxo, as cores moram em Theme/Tokens.xaml (C.Term*).</summary>
    private static TerminalTheme TermTheme() => new()
    {
        DefaultBackground = C("TermBg"),
        DefaultForeground = C("TermFg"),
        DefaultSelectionBackground = C("TermSelection"),
        CursorStyle = CursorStyle.BlinkingBar,
        ColorTable = Enumerable.Range(0, 16).Select(n => C("Term" + n)).ToArray(),
    };
}
