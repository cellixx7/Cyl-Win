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
    private readonly TextBlock _name = new() { FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _activity = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 8, 0) };
    private readonly TextBlock _badge = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Grid _body = new();
    private readonly Button _focusBtn;
    private EasyTerminalControl? _term;
    private (TermPTY term, string cmd, string cwd)? _pending;
    private readonly SolidColorBrush _edge = new(Color.FromArgb(0x29, 255, 255, 255));
    private bool _focused;

    public TerminalTile(AgentSession session)
    {
        Session = session;
        CornerRadius = new CornerRadius(10);
        BorderThickness = new Thickness(1);
        BorderBrush = _edge;
        Background = (Brush)Application.Current.FindResource("Panel");
        Margin = new Thickness(4);
        ClipToBounds = true;

        var head = new DockPanel { Height = 34, Margin = new Thickness(10, 0, 4, 0), LastChildFill = true, Background = Brushes.Transparent };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _focusBtn = IconButton("", "Ampliar este bloco (duplo clique no cabeçalho também)", () => FocusRequested?.Invoke(this));
        buttons.Children.Add(_focusBtn);
        buttons.Children.Add(IconButton("", "Abrir esta conversa no PowerShell (sai do Hub)", () => PopOutRequested?.Invoke(this)));
        buttons.Children.Add(IconButton("", "Fechar o Claude (a conversa fica salva)", () => CloseRequested?.Invoke(this)));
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
        MouseEnter += (_, _) => Fade(_focused ? 0x99 : 0x4D);
        MouseLeave += (_, _) => Fade(_focused ? 0x99 : 0x29);
        IsVisibleChanged += (_, _) => { if (IsVisible) StartPending(); };

        Refresh();
    }

    public void SetFocused(bool focused)
    {
        _focused = focused;
        Fade(focused ? 0x99 : (IsMouseOver ? 0x4D : 0x29));
        ((TextBlock)_focusBtn.Content).Text = focused ? "" : "";
        _focusBtn.ToolTip = focused ? "Voltar para a grade" : "Ampliar este bloco (duplo clique no cabeçalho também)";
    }

    private void Fade(int alpha)
    {
        var to = _focused ? Color.FromArgb((byte)alpha, 0x22, 0xD3, 0xEE) : Color.FromArgb((byte)alpha, 255, 255, 255);
        _edge.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromSeconds(0.3)));
    }

    private static Button IconButton(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource("HubButton"),
            Content = new TextBlock { Style = (Style)Application.Current.FindResource("Icon"), Text = glyph, FontSize = 11 },
            ToolTip = tip, Height = 26, MinWidth = 26, Padding = new Thickness(5, 0, 5, 0),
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
            FontFamilyWhenSettingTheme = new FontFamily("Consolas"),
            FontSizeWhenSettingTheme = s.FontSize,
            Theme = Theme(),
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
                Foreground = (Brush)Application.Current.FindResource("InkFaint"), FontSize = 12,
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

    private static uint C(int rgb) => (uint)(((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF));

    /// <summary>Tema escuro azulado, combinando com o vidro do Cyl Win.</summary>
    private static TerminalTheme Theme() => new()
    {
        DefaultBackground = C(0x0A1A24),
        DefaultForeground = C(0xE6EDF3),
        DefaultSelectionBackground = C(0x1F6F80),
        CursorStyle = CursorStyle.BlinkingBar,
        ColorTable = new[]
        {
            C(0x0A1A24), C(0xF87171), C(0x4ADE80), C(0xFBBF24), C(0x60A5FA), C(0xC084FC), C(0x22D3EE), C(0xD7DEE4),
            C(0x5B6B76), C(0xFCA5A5), C(0x86EFAC), C(0xFDE68A), C(0x93C5FD), C(0xD8B4FE), C(0x7EE7F7), C(0xFFFFFF),
        },
    };
}
