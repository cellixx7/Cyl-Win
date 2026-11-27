using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// Os dois botões do Claude, perto do "Cyl":
///   - o do app: traz o app Claude para a frente (ou abre). Sem modal.
///   - o do Claude Code: clique abre um painel de vidro (fecha ao clicar fora, Esc ou outra janela
///     na frente) com as pastas de D:\Projetos (favoritas no topo, recentes, busca digitando),
///     as opções (conversa, modelo, permissão — ficam lembradas), Abrir / duplo clique e as
///     sessões abertas para trazer o terminal para a frente.
/// O painel é montado quando abre e jogado fora quando fecha.
/// </summary>
public partial class TopBar
{
    private Popup? _code;
    private OutsideClick? _codeOutside;
    private DispatcherTimer? _codeTimer;
    private TextBox? _codeSearch;
    private StackPanel? _codeList, _codeSessions;
    private Button? _codeOpen;
    private string? _codeSelected;
    private readonly List<(Border row, string folder)> _codeRows = new();

    private bool CodeOpen => _code?.IsOpen == true;

    private void SetupClaude()
    {
        // ícone do próprio app Claude (16 px); sem ele fica o asterisco laranja
        var exe = ClaudeCode.DesktopExe();
        if (exe is not null && Native.SmallIcon(exe) is { } img)
        {
            ClaudeIcon.Source = img;
            ClaudeIcon.Visibility = Visibility.Visible;
            ClaudeGlyph.Visibility = Visibility.Collapsed;
        }
    }

    private void ClaudeButton_Click(object sender, RoutedEventArgs e) => ClaudeCode.FocusOrOpenApp();

    private void CodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (CodeOpen) CloseCode();
        else OpenCode();
    }

    // ---------------- abrir / fechar ----------------

    private void OpenCode()
    {
        foreach (var hp in _popups) if (hp.Popup.IsOpen) Close(hp);
        _codeSelected = null;

        var panel = PopupPanel(390, BuildCodePanel());
        _code = new Popup
        {
            PlacementTarget = CodeButton, Placement = PlacementMode.Bottom, VerticalOffset = 12,
            HorizontalOffset = -8, // alinhado à esquerda do botão (ele fica no canto da barra)
            AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, StaysOpen = true, Child = panel,
        };
        _code.Closed += (_, _) => DisposeCode();
        _codeOutside = new OutsideClick(p => Inside(panel, p) || Inside(CodeButton, p), CloseCode);
        _code.IsOpen = true;
        _codeOutside.Start();

        // a barra não pega o foco; o painel precisa dele para dar para digitar na busca
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!CodeOpen || PresentationSource.FromVisual(panel) is not HwndSource src) return;
            long ex = GetWindowLongPtr(src.Handle, -20).ToInt64();
            SetWindowLongPtr(src.Handle, -20, new IntPtr(ex & ~0x08000000L)); // tira o "não ativar"
            ClaudeCode.FocusWindow(src.Handle);
            _codeSearch?.Focus();
            Keyboard.Focus(_codeSearch);
        });

        _codeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _codeTimer.Tick += (_, _) => FillCodeSessions();
        _codeTimer.Start();
    }

    private void CloseCode()
    {
        if (_code is not null) _code.IsOpen = false; // o Closed limpa o resto
    }

    private void DisposeCode()
    {
        _codeOutside?.Stop();
        _codeOutside = null;
        _codeTimer?.Stop();
        _codeTimer = null;
        if (_code is not null) _code.Child = null;
        _code = null;
        _codeSearch = null;
        _codeList = _codeSessions = null;
        _codeOpen = null;
        _codeRows.Clear();
        Native.TrimMemory();
    }

    // ---------------- montagem ----------------

    private StackPanel BuildCodePanel()
    {
        var root = new StackPanel();
        var soft = Brush("InkSoft");

        // cabeçalho
        var head = new DockPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock { Style = (Style)FindResource("Icon"), Text = "\uE756", FontSize = 15, Foreground = Brush("AccentSoft"), Margin = new Thickness(0, 0, 8, 0) });
        titleRow.Children.Add(new TextBlock { Text = "Claude Code", FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(titleRow);
        root.Children.Add(head);

        if (ClaudeCode.Exe() is null)
        {
            root.Children.Add(new TextBlock
            {
                Text = "Não achei o claude.exe neste PC (nem em ~\\.local\\bin, nem no PATH).",
                TextWrapping = TextWrapping.Wrap, Foreground = soft, Margin = new Thickness(0, 8, 0, 2),
            });
            return root;
        }

        // busca
        _codeSearch = new TextBox
        {
            Background = Brushes.Transparent, Foreground = Brush("Ink"), CaretBrush = Brush("Ink"),
            BorderThickness = new Thickness(0), FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center,
            SelectionBrush = Brush("Accent"),
        };
        var hint = new TextBlock { Text = "Buscar pasta…", Foreground = soft, Opacity = 0.7, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        _codeSearch.TextChanged += (_, _) =>
        {
            hint.Visibility = _codeSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _codeSelected = null;
            FillCodeList();
        };
        _codeSearch.PreviewKeyDown += CodeSearch_KeyDown;
        var searchIcon = new TextBlock { Style = (Style)FindResource("Icon"), Text = "\uE721", FontSize = 12, Foreground = soft, Margin = new Thickness(0, 0, 8, 0) };
        var searchDock = new DockPanel();
        DockPanel.SetDock(searchIcon, Dock.Left);
        searchDock.Children.Add(searchIcon);
        searchDock.Children.Add(new Grid { Children = { hint, _codeSearch } });
        root.Children.Add(new Border
        {
            Background = Brush("Track"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 10, 0, 0), Child = searchDock,
        });

        // opções (ficam lembradas)
        root.Children.Add(Segmented("CONVERSA", new[] { ("new", "Nova"), ("continue", "Continuar a última"), ("resume", "Retomar") },
            () => Config.ClaudeStart, v => Config.ClaudeStart = v));
        root.Children.Add(Segmented("MODELO", new[] { ("default", "Padrão"), ("opus", "Opus"), ("sonnet", "Sonnet"), ("haiku", "Haiku") },
            () => Config.ClaudeModel, v => Config.ClaudeModel = v));
        root.Children.Add(Segmented("PERMISSÃO", new[] { ("default", "Normal"), ("acceptEdits", "Aceitar edições"), ("plan", "Plano") },
            () => Config.ClaudePermission, v => Config.ClaudePermission = v));

        // lista de pastas
        _codeList = new StackPanel();
        root.Children.Add(new ScrollViewer
        {
            Content = _codeList, MaxHeight = 300, Margin = new Thickness(0, 8, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        });
        FillCodeList();

        // rodapé: outra pasta / abrir
        var foot = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
        var other = SmallAction("\uE8DA", "Outra pasta…", PickCodeFolder);
        DockPanel.SetDock(other, Dock.Left);
        foot.Children.Add(other);
        _codeOpen = new Button
        {
            Style = (Style)FindResource("DialogButton"), Content = "Abrir", Height = 30, MinWidth = 90,
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x22, 0xD3, 0xEE)), IsEnabled = false,
        };
        _codeOpen.Click += (_, _) => { if (_codeSelected is { } f) LaunchCode(f); };
        DockPanel.SetDock(_codeOpen, Dock.Right);
        foot.Children.Add(_codeOpen);
        // Cyl Code Hub: vários Claudes numa janela, com orquestrador (na pasta escolhida, se houver)
        if (ClaudeCode.HubExe() is not null)
        {
            var hub = new Button
            {
                Style = (Style)FindResource("DialogButton"), Height = 30, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 0), ToolTip = "Abrir no Cyl Code Hub (vários Claudes com orquestrador)",
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new System.Windows.Shapes.Path
                        {
                            Data = Geometry.Parse("F0 M2,0 H14 V8 H2 Z M4,2 H5 V4 H4 Z M11,2 H12 V4 H11 Z M0,4 H2 V6 H0 Z M14,4 H16 V6 H14 Z M3,8 H4 V10 H3 Z M5,8 H6 V10 H5 Z M10,8 H11 V10 H10 Z M12,8 H13 V10 H12 Z"),
                            Fill = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x57)), Width = 16, Height = 10, Stretch = Stretch.Uniform,
                            SnapsToDevicePixels = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0),
                        },
                        new TextBlock { Text = "Hub", VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            hub.Click += (_, _) =>
            {
                string? f = _codeSelected;
                CloseCode();
                if (!ClaudeCode.OpenHub(f)) ShowStatus("Não deu para abrir o Cyl Code Hub", 3);
            };
            DockPanel.SetDock(hub, Dock.Right);
            foot.Children.Add(hub);
        }
        root.Children.Add(foot);

        // sessões abertas
        _codeSessions = new StackPanel();
        root.Children.Add(_codeSessions);
        FillCodeSessions();
        return root;
    }

    private void FillCodeList()
    {
        if (_codeList is null) return;
        _codeList.Children.Clear();
        _codeRows.Clear();
        string q = _codeSearch?.Text.Trim() ?? "";
        bool Match(string f) => q.Length == 0 || ClaudeCode.Name(f).Contains(q, StringComparison.OrdinalIgnoreCase) || f.Contains(q, StringComparison.OrdinalIgnoreCase);

        var shown = new List<string>();
        void Section(string caption, IEnumerable<string> folders)
        {
            var list = folders.Where(f => Match(f) && !shown.Any(s => ClaudeCode.Same(s, f))).ToList();
            if (list.Count == 0) return;
            _codeList.Children.Add(new TextBlock { Text = caption, Style = (Style)FindResource("RowKey"), Margin = new Thickness(0, 8, 0, 2) });
            foreach (var f in list)
            {
                shown.Add(f);
                _codeList.Children.Add(FolderRow(f));
            }
        }
        Section("FAVORITAS", Config.ClaudeFavorites.Where(System.IO.Directory.Exists));
        Section("RECENTES", ClaudeCode.RecentFolders());
        Section(Config.ClaudeCodeRoot.ToUpperInvariant(), ClaudeCode.RootFolders());

        if (_codeRows.Count == 0)
            _codeList.Children.Add(new TextBlock { Text = q.Length > 0 ? "Nenhuma pasta com esse nome." : "Nenhuma pasta encontrada.", Foreground = Brush("InkSoft"), Margin = new Thickness(0, 8, 0, 0) });
        if (_codeSelected is null && q.Length > 0 && _codeRows.Count > 0) Select(_codeRows[0].folder); // Enter abre a primeira
        else PaintRows();
    }

    private Border FolderRow(string folder)
    {
        var dock = new DockPanel();
        var icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = "\uE8B7", FontSize = 14, Foreground = Brush("AccentSoft"), Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);

        bool fav = ClaudeCode.IsFavorite(folder);
        var star = new Button
        {
            Style = (Style)FindResource("SmallButton"), ToolTip = fav ? "Tirar dos favoritos" : "Favoritar",
            Content = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 12, Text = fav ? "\uE735" : "\uE734", Foreground = fav ? Brush("Warm") : Brush("InkSoft") },
        };
        star.Click += (_, _) => { ClaudeCode.ToggleFavorite(folder); FillCodeList(); };
        DockPanel.SetDock(star, Dock.Right);
        dock.Children.Add(star);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = ClaudeCode.Name(folder), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = folder, FontSize = 11, Foreground = Brush("InkSoft"), TextTrimming = TextTrimming.CharacterEllipsis });
        dock.Children.Add(texts);

        var row = new Border
        {
            Child = dock, Background = Brushes.Transparent, CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 4, 4, 4), Margin = new Thickness(-8, 1, -8, 1), Cursor = Cursors.Hand,
        };
        row.MouseEnter += (_, _) => { if (!ClaudeCode.Same(_codeSelected ?? "", folder)) row.Background = Brush("Hover"); };
        row.MouseLeave += (_, _) => PaintRows();
        row.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2) { LaunchCode(folder); e.Handled = true; return; }
            Select(folder);
        };
        _codeRows.Add((row, folder));
        return row;
    }

    private void Select(string folder)
    {
        _codeSelected = folder;
        PaintRows();
        _codeRows.FirstOrDefault(r => ClaudeCode.Same(r.folder, folder)).row?.BringIntoView();
    }

    private void PaintRows()
    {
        var sel = new SolidColorBrush(Color.FromArgb(0x40, 0x22, 0xD3, 0xEE));
        foreach (var (row, folder) in _codeRows)
            row.Background = _codeSelected is not null && ClaudeCode.Same(_codeSelected, folder) ? sel : row.IsMouseOver ? Brush("Hover") : Brushes.Transparent;
        if (_codeOpen is not null)
        {
            _codeOpen.IsEnabled = _codeSelected is not null;
            _codeOpen.Content = _codeSelected is null ? "Abrir" : $"Abrir em {ClaudeCode.Name(_codeSelected)}";
        }
    }

    private void CodeSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (_codeRows.Count == 0) return;
        int i = _codeSelected is null ? -1 : _codeRows.FindIndex(r => ClaudeCode.Same(r.folder, _codeSelected));
        switch (e.Key)
        {
            case Key.Down: Select(_codeRows[Math.Min(_codeRows.Count - 1, i + 1)].folder); e.Handled = true; break;
            case Key.Up: Select(_codeRows[Math.Max(0, i - 1)].folder); e.Handled = true; break;
            case Key.Enter: LaunchCode(_codeSelected ?? _codeRows[0].folder); e.Handled = true; break;
        }
    }

    private void FillCodeSessions()
    {
        if (_codeSessions is null) return;
        _codeSessions.Children.Clear();
        var sessions = ClaudeCode.Sessions();
        _codeSessions.Children.Add(WeatherSep());
        _codeSessions.Children.Add(Caption("SESSÕES ABERTAS"));
        if (sessions.Count == 0)
        {
            _codeSessions.Children.Add(new TextBlock { Text = "Nenhum Claude Code aberto num terminal.", Foreground = Brush("InkSoft"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0) });
            return;
        }
        foreach (var s in sessions)
        {
            string name = s.Folder.Length > 0 ? ClaudeCode.Name(s.Folder) : "Claude Code";
            string title = string.IsNullOrWhiteSpace(s.Title) ? name : s.Title;
            var session = s;
            _codeSessions.Children.Add(Row("\uE756", title, s.Folder.Length > 0 ? s.Folder : "pasta desconhecida", () =>
            {
                CloseCode();
                ClaudeCode.FocusWindow(session.Window);
            }));
        }
    }

    private void LaunchCode(string folder)
    {
        CloseCode();
        if (!ClaudeCode.Launch(folder, Config.ClaudeStart, Config.ClaudeModel, Config.ClaudePermission))
            ShowStatus("Não deu para abrir o Claude Code", 3);
    }

    private void PickCodeFolder()
    {
        CloseCode();
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Abrir o Claude Code em qual pasta?",
            InitialDirectory = System.IO.Directory.Exists(Config.ClaudeCodeRoot) ? Config.ClaudeCodeRoot : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (dlg.ShowDialog() == true) LaunchCode(dlg.FolderName);
    }

    // ---------------- peças do painel ----------------

    /// <summary>Uma linha clicável: ícone, título e uma linha de detalhe.</summary>
    private Border Row(string glyph, string text, string detail, Action click)
    {
        var dock = new DockPanel();
        var icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 14, Foreground = Brush("AccentSoft"), Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        var texts = new StackPanel();
        texts.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = Brush("InkSoft"), TextTrimming = TextTrimming.CharacterEllipsis });
        dock.Children.Add(texts);

        var b = new Border
        {
            Child = dock, Background = Brushes.Transparent, CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(-8, 1, -8, 1), Cursor = Cursors.Hand,
        };
        b.MouseEnter += (_, _) => b.Background = Brush("Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    /// <summary>Botãozinho de texto com ícone.</summary>
    private Button SmallAction(string glyph, string text, Action click)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 12, Margin = new Thickness(0, 0, 6, 0) });
        sp.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Style = (Style)FindResource("SmallButton"), Content = sp, Padding = new Thickness(8, 0, 8, 0), Height = 30 };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Escolha de uma opção entre poucas, em "pílulas" lado a lado.</summary>
    private StackPanel Segmented(string caption, (string value, string label)[] options, Func<string> get, Action<string> set)
    {
        var box = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        box.Children.Add(new TextBlock { Text = caption, Style = (Style)FindResource("RowKey"), Margin = new Thickness(0, 0, 0, 4) });
        var row = new WrapPanel();
        var buttons = new List<(Button b, string v)>();
        var selected = new SolidColorBrush(Color.FromArgb(0x55, 0x22, 0xD3, 0xEE));
        void Paint()
        {
            string cur = get();
            foreach (var (b, v) in buttons) b.Background = v == cur ? selected : Brush("Track");
        }
        foreach (var (value, label) in options)
        {
            var b = new Button
            {
                Style = (Style)FindResource("DialogButton"), Content = label, Height = 26, MinWidth = 0, Focusable = false,
                Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), FontSize = 12,
            };
            b.Click += (_, _) => { set(value); Paint(); };
            buttons.Add((b, value));
            row.Children.Add(b);
        }
        Paint();
        box.Children.Add(row);
        return box;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
