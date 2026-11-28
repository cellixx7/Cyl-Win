using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CylWin;

/// <summary>
/// O botão "Limpeza" da ilha do Sistema (as faíscas). Clicando: o painel com o que pode sair e
/// quanto ocupa (medido em segundo plano), uma caixa por item (lembrada no config.json,
/// "limpezaItens") e "Limpar agora". Durante: a barra de progresso; no fim: quanto saiu de cada
/// item e quantos arquivos em uso ficaram. O trabalho em si mora em <see cref="Cleanup"/>.
/// </summary>
public partial class TopBar
{
    private IconButton? _cleanButton;
    private HoverPopup? _cleanPop;
    private readonly Dictionary<string, CleanRow> _cleanRows = new();
    private readonly Dictionary<string, CleanResult> _cleanSizes = new();
    private readonly Dictionary<string, CleanResult> _cleanDone = new();
    private readonly Dictionary<string, string> _cleanBlocked = new();
    private HashSet<string> _cleanSelected = new();
    private DateTime _cleanMeasuredAt = DateTime.MinValue;
    private bool _cleanMeasuring, _cleanRunning, _cleanFinished;
    private bool? _cleanTaskInstalled;
    private TextBlock? _cleanStatus, _cleanSkipped, _cleanAdminHint;
    private Border? _cleanTrack, _cleanFill;
    private Button? _cleanGo;
    private double _cleanFraction;

    private sealed class CleanRow
    {
        public required Border Root;
        public required LineIcon Check;
        public required TextBlock Size, Note;
    }

    private void SetupCleanup()
    {
        _cleanButton = new IconButton("Sparkles", 16, "Limpeza: apagar arquivos temporários") { Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(4, 0, 0, 0) };
        _cleanButton.Click += (_, _) => ToggleCleanPopup();
        var panel = (Panel)PcButton.Parent;
        panel.Children.Insert(panel.Children.IndexOf(PcButton) + 1, _cleanButton);

        // no menu do botão direito também (quando a barra está estreita, o botão some)
        var item = new MenuItem { Header = "Limpeza…", Icon = LineIcon.Of("Sparkles") };
        item.Click += (_, _) => OpenCleanPopup();
        var menu = Bar.ContextMenu;
        menu.Items.Insert(Math.Min(1, menu.Items.Count), item);

        var saved = Config.CleanupSelected;
        _cleanSelected = saved is null
            ? Cleanup.Items.Where(i => i.DefaultOn).Select(i => i.Id).ToHashSet()
            : saved.Where(id => Cleanup.Find(id) is not null).ToHashSet();
    }

    /// <summary>Para o autoteste: o painel com tamanhos de exemplo (sem medir nem apagar nada).</summary>
    internal FrameworkElement CleanSample(bool finished)
    {
        var panel = PopupPanel(400, BuildCleanPanel());
        long mb = 1024 * 1024;
        foreach (var (item, i) in Cleanup.Items.Select((it, i) => (it, i)))
            _cleanSizes[item.Id] = new CleanResult(item.Id, (i * 37 % 11) * 23 * mb + 300 * 1024, 10, 0, null);
        _cleanBlocked["brave"] = "Brave";
        _cleanTaskInstalled = false;
        if (finished)
        {
            _cleanFinished = true;
            foreach (var item in Cleanup.Items.Where(i => _cleanSelected.Contains(i.Id)))
                _cleanDone[item.Id] = item.Id == "brave"
                    ? new CleanResult(item.Id, 0, 0, 0, "Pulado: Brave está aberto.")
                    : _cleanSizes[item.Id] with { Skipped = 3 };
        }
        PaintClean();
        return panel;
    }

    private void ToggleCleanPopup()
    {
        if (_cleanPop?.Popup.IsOpen == true) Close(_cleanPop);
        else OpenCleanPopup();
    }

    private void OpenCleanPopup()
    {
        _cleanPop ??= MakePopup(_cleanButton!, PopupPanel(400, BuildCleanPanel()), 500);
        // com o botão escondido (barra estreita), o painel abre embaixo do Sistema
        _cleanPop.Popup.PlacementTarget = _cleanButton!.IsVisible ? _cleanButton : PcButton;
        CloseOthers(_cleanPop);
        if (!_cleanRunning && _cleanFinished && (DateTime.Now - _cleanMeasuredAt).TotalSeconds > 60)
        {
            _cleanFinished = false; // o resultado ficou velho: volta a mostrar o que dá para limpar
            _cleanDone.Clear();
        }
        PaintClean();
        Open(_cleanPop);
        if (!_cleanRunning && !_cleanFinished && (DateTime.Now - _cleanMeasuredAt).TotalSeconds > 60) _ = MeasureCleanAsync();
    }

    private UIElement BuildCleanPanel()
    {
        var root = new StackPanel();
        var titles = new StackPanel { Margin = new Thickness(0, 0, 0, Theme.Space3) };
        titles.Children.Add(new TextBlock { Text = "Limpeza", FontSize = Theme.TextTitle, FontWeight = FontWeights.SemiBold });
        titles.Children.Add(new TextBlock
        {
            Text = "Apaga arquivos temporários e caches para liberar espaço. Documentos, fotos, senhas e jogos não são tocados.",
            FontSize = Theme.TextCaption, Foreground = Brush("TextSoft"), TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(titles);

        var list = new StackPanel();
        foreach (var item in Cleanup.Items) list.Children.Add(CleanRowFor(item));
        root.Children.Add(new ScrollViewer
        {
            Content = list, MaxHeight = 500, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, // rola com a roda do mouse, como nas configurações
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(-Theme.Space2, 0, -Theme.Space2, 0),
        });

        _cleanAdminHint = new TextBlock
        {
            Text = "As pastas do Windows vão pedir permissão de administrador.", FontSize = Theme.TextCaption,
            Foreground = Brush("TextSoft"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, Theme.Space2, 0, 0), Visibility = Visibility.Collapsed,
        };
        root.Children.Add(_cleanAdminHint);

        _cleanFill = new Border { Background = Brush("Accent"), CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _cleanTrack = new Border
        {
            Height = 6, CornerRadius = new CornerRadius(3), Background = Brush("FillEmpty"), Child = _cleanFill,
            Margin = new Thickness(0, Theme.Space3, 0, 0), Visibility = Visibility.Collapsed,
        };
        _cleanTrack.SizeChanged += (_, _) => PaintCleanFill();
        root.Children.Add(_cleanTrack);

        var foot = new DockPanel { Margin = new Thickness(0, Theme.Space3, 0, 0), LastChildFill = true };
        _cleanGo = new Button
        {
            Style = (Style)FindResource("DialogButton"), Content = "Limpar agora", FontWeight = FontWeights.SemiBold,
            Background = Brush("Accent"), Foreground = Brush("AccentInk"), Margin = new Thickness(Theme.Space2, 0, 0, 0),
        };
        _cleanGo.Click += (_, _) =>
        {
            if (_cleanRunning) return;
            if (_cleanFinished) { _cleanFinished = false; _cleanDone.Clear(); PaintClean(); _ = MeasureCleanAsync(); }
            else _ = RunCleanAsync();
        };
        DockPanel.SetDock(_cleanGo, Dock.Right);
        foot.Children.Add(_cleanGo);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _cleanStatus = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        _cleanSkipped = new TextBlock { FontSize = Theme.TextCaption, Foreground = Brush("TextSoft"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        texts.Children.Add(_cleanStatus);
        texts.Children.Add(_cleanSkipped);
        foot.Children.Add(texts);
        root.Children.Add(foot);
        return root;
    }

    private Border CleanRowFor(CleanItem item)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var check = LineIcon.Of("Square", 17);
        check.VerticalAlignment = VerticalAlignment.Top;
        check.Margin = new Thickness(0, 1, Theme.Space3, 0);
        g.Children.Add(check);

        var texts = new StackPanel();
        texts.Children.Add(new TextBlock { Text = item.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = item.Description, FontSize = Theme.TextCaption, Foreground = Brush("TextSoft"), TextWrapping = TextWrapping.Wrap });
        var note = new TextBlock { FontSize = Theme.TextCaption, Foreground = Brush("TextSoft"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, FontStyle = FontStyles.Italic };
        texts.Children.Add(note);
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);

        var size = new TextBlock
        {
            FontFamily = Theme.MonoFont, FontSize = Theme.TextSmall, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(Theme.Space3, 1, 0, 0), MinWidth = 64, TextAlignment = TextAlignment.Right,
        };
        Grid.SetColumn(size, 2);
        g.Children.Add(size);

        var row = new Border
        {
            Child = g, Padding = new Thickness(Theme.Space2, 7, Theme.Space2, 7), CornerRadius = new CornerRadius(Theme.RadiusItem),
            Background = Brushes.Transparent, Cursor = Cursors.Hand,
        };
        row.MouseEnter += (_, _) => { if (!_cleanRunning) row.Background = Brush("Fill"); };
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (_cleanRunning) return;
            if (!_cleanSelected.Remove(item.Id)) _cleanSelected.Add(item.Id);
            Config.CleanupSelected = Cleanup.Items.Where(i => _cleanSelected.Contains(i.Id)).Select(i => i.Id).ToList();
            if (_cleanFinished) { _cleanFinished = false; _cleanDone.Clear(); }
            PaintClean();
        };
        _cleanRows[item.Id] = new CleanRow { Root = row, Check = check, Size = size, Note = note };
        return row;
    }

    /// <summary>Redesenha o painel a partir do estado (caixas, tamanhos, notas, rodapé).</summary>
    private void PaintClean()
    {
        if (_cleanStatus is null) return;
        long total = 0;
        int count = 0;
        foreach (var item in Cleanup.Items)
        {
            var r = _cleanRows[item.Id];
            bool on = _cleanSelected.Contains(item.Id);
            r.Check.Data = LineIcon.Geometry(on ? "CheckSquare" : "Square");
            r.Check.Foreground = on ? Brush("Accent") : Brush("TextSoft");
            r.Root.Opacity = _cleanRunning && !on ? 0.45 : 1;
            r.Root.Cursor = _cleanRunning ? Cursors.Arrow : Cursors.Hand;

            string? note = null;
            if (_cleanFinished || _cleanRunning)
            {
                if (_cleanDone.TryGetValue(item.Id, out var d))
                {
                    r.Size.Text = d.Bytes > 0 ? "−" + Cleanup.Size(d.Bytes) : on ? "0 B" : "";
                    r.Size.Foreground = Brush(d.Bytes > 0 ? "Accent" : "TextSoft");
                    note = d.Note;
                }
                else
                {
                    r.Size.Text = on && _cleanRunning ? "…" : _cleanSizes.TryGetValue(item.Id, out var s0) ? Cleanup.Size(s0.Bytes) : "";
                    r.Size.Foreground = Brush("TextSoft");
                }
            }
            else
            {
                if (_cleanSizes.TryGetValue(item.Id, out var s))
                {
                    r.Size.Text = s.Note is not null ? "—" : s.Bytes == 0 ? "vazio" : Cleanup.Size(s.Bytes);
                    r.Size.Foreground = Brush(on && s.Bytes > 0 ? "Text" : "TextSoft");
                    if (on) { total += s.Bytes; if (s.Bytes > 0) count++; }
                    note = Sentence(s.Note);
                }
                else { r.Size.Text = _cleanMeasuring ? "medindo…" : ""; r.Size.Foreground = Brush("TextSoft"); }
                if (_cleanBlocked.TryGetValue(item.Id, out var app)) note = $"Feche {app} para limpar este item.";
            }
            r.Note.Text = note ?? "";
            r.Note.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
        }

        bool anyAdmin = Cleanup.Items.Any(i => i.Admin && _cleanSelected.Contains(i.Id));
        _cleanAdminHint!.Visibility = anyAdmin && _cleanTaskInstalled == false && !_cleanFinished ? Visibility.Visible : Visibility.Collapsed;
        _cleanTrack!.Visibility = _cleanRunning ? Visibility.Visible : Visibility.Collapsed;
        _cleanSkipped!.Visibility = Visibility.Collapsed;
        _cleanGo!.IsEnabled = !_cleanRunning && (_cleanFinished || _cleanSelected.Count > 0);
        _cleanGo.Opacity = _cleanGo.IsEnabled ? 1 : 0.5;
        _cleanGo.Content = _cleanRunning ? "Limpando…" : _cleanFinished ? "Medir de novo" : "Limpar agora";

        if (_cleanRunning) return; // o texto de andamento vem de RunCleanAsync
        if (_cleanFinished)
        {
            long freed = _cleanDone.Values.Sum(d => d.Bytes);
            int skipped = _cleanDone.Values.Sum(d => d.Skipped);
            _cleanStatus.Text = freed > 0 ? $"Pronto: {Cleanup.Size(freed)} liberados." : "Pronto: não havia nada para apagar.";
            if (skipped > 0)
            {
                _cleanSkipped.Text = skipped == 1 ? "1 arquivo em uso foi pulado (é normal)." : $"{skipped} arquivos em uso foram pulados (é normal).";
                _cleanSkipped.Visibility = Visibility.Visible;
            }
        }
        else if (_cleanSelected.Count == 0) _cleanStatus.Text = "Marque o que quer limpar.";
        else if (_cleanMeasuring && _cleanSizes.Count < Cleanup.Items.Count) _cleanStatus.Text = "Medindo…";
        else _cleanStatus.Text = $"Cerca de {Cleanup.Size(total)} para liberar";
    }

    /// <summary>"sem permissão" → "Sem permissão." (as notas embaixo de cada item).</summary>
    private static string? Sentence(string? s) =>
        string.IsNullOrEmpty(s) ? null : char.ToUpper(s[0]) + s[1..] + (s.EndsWith('.') ? "" : ".");

    private void PaintCleanFill()
    {
        if (_cleanTrack is null || _cleanFill is null) return;
        _cleanFill.Width = Math.Max(0, _cleanTrack.ActualWidth * Math.Clamp(_cleanFraction, 0, 1));
    }

    /// <summary>Mede cada item em segundo plano, um por vez, e atualiza a linha quando chega.</summary>
    private async Task MeasureCleanAsync()
    {
        if (_cleanMeasuring) return;
        _cleanMeasuring = true;
        _cleanSizes.Clear();
        _cleanBlocked.Clear();
        PaintClean();
        try
        {
            _cleanTaskInstalled ??= await CleanupElevation.TaskInstalledAsync();
            foreach (var item in Cleanup.Items)
            {
                var (r, blocked) = await Task.Run(() => (Cleanup.Measure(item), Cleanup.BlockingApp(item)));
                _cleanSizes[item.Id] = r;
                if (blocked is not null) _cleanBlocked[item.Id] = blocked;
                if (_cleanPop?.Popup.IsOpen == true) PaintClean();
            }
            _cleanMeasuredAt = DateTime.Now;
        }
        finally
        {
            _cleanMeasuring = false;
            PaintClean();
        }
    }

    /// <summary>Limpa o que está marcado: os itens do usuário aqui mesmo e, ao mesmo tempo, os do Windows no processo elevado.</summary>
    private async Task RunCleanAsync()
    {
        var chosen = Cleanup.Items.Where(i => _cleanSelected.Contains(i.Id)).ToList();
        if (chosen.Count == 0 || _cleanRunning) return;
        while (_cleanMeasuring) await Task.Delay(100); // não mede e apaga ao mesmo tempo
        _cleanRunning = true;
        _cleanDone.Clear();
        _cleanFraction = 0;
        PaintClean();

        var admin = chosen.Where(i => i.Admin).ToList();
        var user = chosen.Where(i => !i.Admin).ToList();
        string? userNow = null, adminNow = null;
        long adminLive = 0;
        void Status()
        {
            _cleanFraction = (double)_cleanDone.Count / chosen.Count;
            PaintCleanFill();
            string? now = userNow ?? adminNow;
            _cleanStatus!.Text = now is not null ? $"Limpando: {now}…" : "Terminando…";
            if (adminNow is not null && adminLive > 0 && userNow is null) _cleanStatus.Text += $" ({Cleanup.Size(adminLive)})";
            PaintClean();
        }

        Task adminTask = Task.CompletedTask;
        if (admin.Count > 0)
        {
            adminNow = admin[0].Title;
            adminTask = RunAdminPart(admin, (cur, live) => { adminNow = cur; adminLive = live; Status(); });
        }

        foreach (var item in user)
        {
            if (await Task.Run(() => Cleanup.BlockingApp(item)) is { } app)
            {
                _cleanDone[item.Id] = new CleanResult(item.Id, 0, 0, 0, $"Pulado: {app} está aberto.");
                Status();
                continue;
            }
            userNow = item.Title;
            Status();
            var r = await Task.Run(() => Cleanup.Clean(item, null, CancellationToken.None));
            _cleanDone[item.Id] = Pretty(r);
            userNow = null;
            Status();
        }
        await adminTask;

        _cleanRunning = false;
        _cleanFinished = true;
        _cleanMeasuredAt = DateTime.Now;
        _cleanSizes.Clear();
        PaintClean();
        long freed = _cleanDone.Values.Sum(d => d.Bytes);
        if (_cleanPop?.Popup.IsOpen != true) ShowStatus(freed > 0 ? $"Limpeza: {Cleanup.Size(freed)} liberados" : "Limpeza: nada para apagar", 4);
        Native.TrimMemory();

        async Task RunAdminPart(List<CleanItem> items, Action<string?, long> live)
        {
            var (results, why) = await CleanupElevation.RunAsync(items, (cur, bytes, done) =>
            {
                foreach (var d in done) _cleanDone[d.Id] = Pretty(d);
                live(cur is null ? null : Cleanup.Find(cur)?.Title, bytes);
            });
            if (results is not null)
            {
                _cleanTaskInstalled = await CleanupElevation.TaskInstalledAsync();
                foreach (var d in results) _cleanDone[d.Id] = Pretty(d);
            }
            foreach (var item in items)
                if (!_cleanDone.ContainsKey(item.Id))
                    _cleanDone[item.Id] = new CleanResult(item.Id, 0, 0, 0, $"Pulado: {why ?? "não terminou"}.");
            adminNow = null;
            Status();
        }

        static CleanResult Pretty(CleanResult r) => r with { Note = Sentence(r.Note) };
    }
}
