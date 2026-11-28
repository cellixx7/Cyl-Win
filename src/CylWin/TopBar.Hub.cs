using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CylWin;

/// <summary>
/// O botão do Claude Code (o bonequinho) virou um monitor do Cyl Code Hub:
///   - no botão: um ponto (roxo pulsando = algum Claude trabalhando; amarelo = algum esperando
///     você) e quantos projetos estão rodando;
///   - passando o mouse (ou clicando): o painel com cada projeto, o estado do orquestrador, o
///     consumo e os trabalhadores com as etapas. Clicar num projeto abre o Hub nele;
///   - o alfinete fixa o monitor na tela (<see cref="HubWidget"/>); "Nova sessão no terminal…"
///     abre o painel antigo de pastas.
/// Os dados vêm do status.json do Hub (<see cref="HubStatus"/>), sem polling.
/// </summary>
public partial class TopBar
{
    private HoverPopup? _hubPop;
    private StackPanel? _hubBody;
    private HubWidget? _hubWidget;
    private bool _codeDotPulsing;

    private void SetupHubMonitor()
    {
        HubStatus.Changed += OnHubChanged;
        ClaudeUsage.Changed += () => { if (_hubPop?.Popup.IsOpen == true) FillHubPopup(); };
        HubStatus.EnsureWatching(Dispatcher);
        HoverOpen(CodeButton, OpenHubPopup);
        if (Config.Bool("hubWidget") == true) SetHubPinned(true);
        OnHubChanged();
    }

    /// <summary>Do relógio (1 s): pasta que apareceu, Hub que morreu, "há X min".</summary>
    private void HubTick()
    {
        if (_ticks % 10 == 0)
        {
            HubStatus.EnsureWatching(Dispatcher);
            if (HubStatus.HubOpen) HubStatus.CheckAlive();
        }
        if (_ticks % 30 == 0 && (HubStatus.Projects.Count > 0 || ClaudeUsage.Enabled)) // "há X min" e "zera em…"
        {
            if (_hubPop?.Popup.IsOpen == true) FillHubPopup();
            _hubWidget?.Refresh();
        }
        _hubWidget?.SetFullscreen(_fullscreen);
    }

    private void OnHubChanged()
    {
        int n = HubStatus.Projects.Count;
        CodeIndicator.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        CodeCount.Text = n.ToString();
        CodeCount.Visibility = n > 1 ? Visibility.Visible : Visibility.Collapsed;

        string state = HubStatus.AnyNeedsYou ? "NeedsYou" : HubStatus.AnyBusy ? "Working" : HubStatus.Projects.FirstOrDefault()?.State ?? "Stopped";
        CodeDot.Fill = HubView.Dot(state).Fill;
        bool pulse = state == "Working";
        if (pulse != _codeDotPulsing)
        {
            _codeDotPulsing = pulse;
            if (pulse)
                CodeDot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.3, TimeSpan.FromMilliseconds(900))
                    { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
            else { CodeDot.BeginAnimation(OpacityProperty, null); CodeDot.Opacity = 1; }
        }

        CodeButton.ToolTip = n switch
        {
            0 => HubStatus.HubOpen ? "Claude Code: nenhum Claude rodando no Hub" : "Claude Code: monitor do Cyl Code Hub",
            1 => $"Claude Code: {HubStatus.Projects[0].Name} · {HubView.StateText(HubStatus.Projects[0].State).ToLowerInvariant()}",
            _ => $"Claude Code: {n} projetos rodando",
        };

        if (_hubPop?.Popup.IsOpen == true) FillHubPopup();
    }

    private void CodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_hubPop?.Popup.IsOpen == true) Close(_hubPop);
        else OpenHubPopup();
    }

    private void OpenHubPopup()
    {
        if (CodeOpen) return; // o painel de pastas está aberto: ele manda
        if (_hubPop is null)
        {
            var root = new StackPanel();

            // cabeçalho: título + fixar na tela
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, Theme.Space3) };
            var pin = new IconButton("Pin", 15, "Fixar na tela (fica visível por cima das janelas)") { Width = 30, Height = 30, Padding = new Thickness(0) };
            pin.Click += (_, _) => { SetHubPinned(true); Close(_hubPop!); };
            DockPanel.SetDock(pin, Dock.Right);
            head.Children.Add(pin);
            var titles = new StackPanel();
            titles.Children.Add(new TextBlock { Text = "Claude Code", FontSize = Theme.TextTitle, FontWeight = FontWeights.SemiBold });
            titles.Children.Add(new TextBlock { Text = "Orquestradores e trabalhadores do Cyl Code Hub", FontSize = Theme.TextCaption, Foreground = Brush("TextSoft") });
            head.Children.Add(titles);
            root.Children.Add(head);

            _hubBody = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                Content = _hubBody, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
            });

            // rodapé: as ações de antes, agora secundárias
            var foot = new WrapPanel { Margin = new Thickness(-8, Theme.Space2, -8, 0) };
            foot.Children.Add(SmallAction("Terminal", "Nova sessão no terminal…", () => { Close(_hubPop!); OpenCode(); }));
            if (ClaudeCode.HubExe() is not null)
                foot.Children.Add(SmallAction("External", "Abrir o Hub", () => { Close(_hubPop!); if (!ClaudeCode.OpenHub(null)) ShowStatus("Não deu para abrir o Cyl Code Hub", 3); }));
            root.Children.Add(foot);

            _hubPop = MakePopup(CodeButton, PopupPanel(380, root), 500);
        }
        CloseOthers(_hubPop);
        ClaudeUsage.Poke();
        FillHubPopup();
        Open(_hubPop);
        _hubPop.Popup.HorizontalOffset = -8 - Theme.ShadowPad; // o botão fica no canto: alinha pela esquerda
    }

    private void FillHubPopup()
    {
        if (_hubBody is null) return;
        _hubBody.Children.Clear();
        if (ClaudeUsage.Enabled) _hubBody.Children.Add(UsageView.Card());
        if (HubStatus.Projects.Count == 0) { _hubBody.Children.Add(HubView.Empty()); return; }
        foreach (var p in HubStatus.Projects) _hubBody.Children.Add(HubView.Card(p, OpenProjectInHub));
    }

    private void OpenProjectInHub(HubProject p)
    {
        if (_hubPop?.Popup.IsOpen == true) Close(_hubPop);
        if (!ClaudeCode.OpenHub(p.Folder)) ShowStatus("Não deu para abrir o Cyl Code Hub", 3);
    }

    /// <summary>Liga/desliga o monitor fixado na tela (e lembra no config.json).</summary>
    private void SetHubPinned(bool on)
    {
        HubPinItem.IsChecked = on;
        if (Config.Bool("hubWidget") != on) Config.Put("hubWidget", on);
        if (on)
        {
            if (_hubWidget is not null) return;
            _hubWidget = new HubWidget(OpenProjectInHub, () => SetHubPinned(false));
            _hubWidget.Show();
        }
        else
        {
            _hubWidget?.Close();
            _hubWidget = null;
            Native.TrimMemory();
        }
    }

    private void HubPin_Click(object sender, RoutedEventArgs e) => SetHubPinned(HubPinItem.IsChecked);
}
