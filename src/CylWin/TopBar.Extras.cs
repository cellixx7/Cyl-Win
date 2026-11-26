using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CylWin;

/// <summary>Calendário com agenda (clique na data/hora) e notificações (clique no sino).</summary>
public partial class TopBar
{
    private Agenda? _agenda;
    private WinNotifications? _notifs;

    // ---------------- calendário ----------------

    private HoverPopup? _cal;
    private TextBlock? _calTime, _calDate, _calMonth;
    private UniformGrid? _calGrid;
    private StackPanel? _calDay, _calNext, _calSetup;
    private DateTime _calMonthShown = DateTime.Today;
    private DateTime _calSelected = DateTime.Today;

    private void OpenCalendar()
    {
        if (_cal is null)
        {
            var root = new StackPanel();
            _calTime = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Brush("Ink") };
            _calDate = new TextBlock { Foreground = Brush("InkSoft"), Margin = new Thickness(0, 0, 0, 10) };
            root.Children.Add(_calTime);
            root.Children.Add(_calDate);

            // cabeçalho do mês: nome · ‹ Hoje ›
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var nav = new StackPanel { Orientation = Orientation.Horizontal };
            nav.Children.Add(IconButton("", "Mês anterior", () => ShowMonth(_calMonthShown.AddMonths(-1))));
            nav.Children.Add(TextButton("Hoje", () => { _calSelected = DateTime.Today; ShowMonth(DateTime.Today); }));
            nav.Children.Add(IconButton("", "Próximo mês", () => ShowMonth(_calMonthShown.AddMonths(1))));
            DockPanel.SetDock(nav, Dock.Right);
            head.Children.Add(nav);
            _calMonth = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("Ink") };
            head.Children.Add(_calMonth);
            root.Children.Add(head);

            // dias da semana, de segunda a domingo
            var week = new UniformGrid { Columns = 7 };
            foreach (var d in new[] { "seg", "ter", "qua", "qui", "sex", "sáb", "dom" })
                week.Children.Add(new TextBlock { Text = d, FontSize = 11, Foreground = Brush("InkSoft"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 4) });
            root.Children.Add(week);

            _calGrid = new UniformGrid { Columns = 7, Rows = 6 };
            root.Children.Add(_calGrid);

            root.Children.Add(new Border { Height = 1, Background = Brush("Edge"), Margin = new Thickness(0, 10, 0, 2) });
            _calDay = new StackPanel();
            _calNext = new StackPanel();
            _calSetup = new StackPanel();
            root.Children.Add(_calDay);
            root.Children.Add(_calNext);
            root.Children.Add(_calSetup);

            _cal = MakePopup(ClockButton, PopupPanel(320, root), 500);
        }

        _agenda ??= new Agenda();
        _calSelected = DateTime.Today;
        UpdateCalendarClock();
        ShowMonth(DateTime.Today);
        CloseOthers(_cal);
        Open(_cal);
        _ = RefreshAgendaAsync();
    }

    private void UpdateCalendarClock()
    {
        var now = DateTime.Now;
        _calTime!.Text = now.ToString("HH:mm:ss", PtBr);
        _calDate!.Text = Capitalize(now.ToString("dddd, d 'de' MMMM 'de' yyyy", PtBr));
    }

    private void ShowMonth(DateTime month)
    {
        _calMonthShown = new DateTime(month.Year, month.Month, 1);
        _calMonth!.Text = Capitalize(_calMonthShown.ToString("MMMM yyyy", PtBr));
        _calGrid!.Children.Clear();

        int offset = ((int)_calMonthShown.DayOfWeek + 6) % 7; // segunda = 0
        var first = _calMonthShown.AddDays(-offset);
        for (int i = 0; i < 42; i++)
        {
            var day = first.AddDays(i);
            _calGrid.Children.Add(DayCell(day, day.Month == _calMonthShown.Month));
        }
        ShowDayEvents();
        ShowUpcoming();
    }

    private UIElement DayCell(DateTime day, bool inMonth)
    {
        bool today = day == DateTime.Today;
        bool selected = day == _calSelected && !today;
        var firstEvent = _agenda?.OnDay(day).FirstOrDefault();
        bool hasEvents = firstEvent is not null;

        var number = new TextBlock
        {
            Text = day.Day.ToString(), HorizontalAlignment = HorizontalAlignment.Center,
            FontWeight = today ? FontWeights.Bold : FontWeights.Normal,
            Foreground = today ? new SolidColorBrush(Color.FromRgb(0x0C, 0x22, 0x30)) : Brush(inMonth ? "Ink" : "InkSoft"),
            Opacity = inMonth || today ? 1 : 0.45,
        };
        var dot = new Border
        {
            Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 1, 0, 0),
            Background = today ? new SolidColorBrush(Color.FromRgb(0x0C, 0x22, 0x30)) : EventBrush(firstEvent),
            Visibility = hasEvents ? Visibility.Visible : Visibility.Hidden,
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(number);
        stack.Children.Add(dot);

        var cell = new Border
        {
            Height = 34, Margin = new Thickness(1), CornerRadius = new CornerRadius(8), Child = stack, Cursor = Cursors.Hand,
            Background = today ? Brush("Accent") : selected ? Brush("Hover") : Brushes.Transparent,
            BorderBrush = selected ? Brush("Edge") : null, BorderThickness = new Thickness(selected ? 1 : 0),
        };
        if (!today && !selected)
        {
            cell.MouseEnter += (_, _) => cell.Background = Brush("Hover");
            cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
        }
        cell.MouseLeftButtonUp += (_, _) =>
        {
            _calSelected = day;
            ShowMonth(day.Month == _calMonthShown.Month ? _calMonthShown : day);
        };
        return cell;
    }

    private void ShowDayEvents()
    {
        _calDay!.Children.Clear();
        ShowAgendaSetup();
        if (_agenda is null || !_agenda.Configured) return;

        string label = _calSelected == DateTime.Today ? "HOJE"
            : _calSelected == DateTime.Today.AddDays(1) ? "AMANHÃ"
            : _calSelected.ToString("ddd, d MMM", PtBr).Replace(".", "").ToUpper(PtBr);
        _calDay.Children.Add(Caption(label));

        var events = _agenda.OnDay(_calSelected).ToList();
        if (events.Count == 0) _calDay.Children.Add(Soft("Nada marcado."));
        foreach (var ev in events) _calDay.Children.Add(EventLine(ev, showDay: false));

    }

    private void ShowUpcoming()
    {
        _calNext!.Children.Clear();
        if (_agenda is null || !_agenda.Configured || _calSelected == DateTime.Today) return;
        var next = _agenda.Upcoming(5).ToList();
        _calNext.Children.Add(Caption("PRÓXIMOS"));
        if (next.Count == 0) _calNext.Children.Add(Soft("Nada hoje nem amanhã."));
        foreach (var ev in next) _calNext.Children.Add(EventLine(ev, showDay: true));
    }

    private bool _loggingIn;

    /// <summary>Rodapé da agenda: "Entrar com Google" sem login; com login, a conta, o estado e Sair.</summary>
    private void ShowAgendaSetup()
    {
        _calSetup!.Children.Clear();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-6, 2, 0, 0) };

        if (GoogleCalendar.LoggedIn)
        {
            string status = _agenda?.Offline == true
                ? $"offline · atualizado às {_agenda.LastSync:HH:mm}"
                : _agenda?.LastSync is { } t ? $"atualizado às {t:HH:mm}" : "sincronizando…";
            _calSetup.Children.Add(Soft($"{GoogleCalendar.Account ?? "Conta Google"} · {status}", 11));
            buttons.Children.Add(TextButton("Atualizar", () => _ = RefreshAgendaAsync(force: true)));
            buttons.Children.Add(TextButton("Sair da conta", () =>
            {
                _agenda?.Google.Logout();
                _agenda?.ClearCache();
                ShowMonth(_calMonthShown);
            }));
        }
        else
        {
            _calSetup.Children.Add(Caption("GOOGLE AGENDA"));
            if (_loggingIn)
                _calSetup.Children.Add(Soft("Termine o login no navegador que abriu…"));
            else if (!GoogleCalendar.HasClient)
                _calSetup.Children.Add(Soft("Para entrar com sua conta, falta configurar o acesso ao Google uma vez: " +
                                            "salvar o google-client.json na pasta do Cyl Win. O passo a passo está em \"Como configurar\"."));
            else
                _calSetup.Children.Add(Soft("Entre com sua conta para ver seus eventos aqui."));

            if (GoogleCalendar.HasClient && !_loggingIn)
                buttons.Children.Add(TextButton("Entrar com Google", () => _ = LoginGoogleAsync()));
            buttons.Children.Add(TextButton("Como configurar", OpenSetupHelp));
            if (!GoogleCalendar.HasClient)
                buttons.Children.Add(TextButton("Abrir pasta", () =>
                {
                    System.IO.Directory.CreateDirectory(Config.Folder);
                    try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Config.Folder}\"") { UseShellExecute = true }); } catch { }
                }));
            if (Config.GoogleIcsUrls.Count > 0)
                buttons.Children.Add(TextButton("Atualizar", () => _ = RefreshAgendaAsync(force: true)));
        }
        if (_agenda?.Error is { } err) _calSetup.Children.Add(Soft(err, 11));
        _calSetup.Children.Add(buttons);
    }

    private async Task LoginGoogleAsync()
    {
        _agenda ??= new Agenda();
        _loggingIn = true;
        ShowAgendaSetup();
        bool ok = await _agenda.Google.LoginAsync();
        _loggingIn = false;
        if (ok) await RefreshAgendaAsync(force: true);
        if (_cal?.Popup.IsOpen == true) ShowMonth(_calMonthShown);
    }

    /// <summary>Abre o README na seção do Google (a cópia local, se o app estiver na pasta do projeto).</summary>
    private static void OpenSetupHelp()
    {
        var local = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "src", "CylWin", "README.md"));
        if (System.IO.File.Exists(local))
            try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{local}\"") { UseShellExecute = true }); return; } catch { }
        Run("https://github.com/cellixx7/Cyl-Win/blob/claude/project-thread-4izaqq/src/CylWin/README.md#ligar-o-google-agenda");
    }

    private UIElement EventLine(AgendaEvent ev, bool showDay)
    {
        string when = ev.AllDay ? "Dia todo" : ev.Start.ToString("HH:mm", PtBr);
        if (showDay) when = (ev.Start.Date == DateTime.Today ? "Hoje " : "Amanhã ") + when;
        var g = new DockPanel { Margin = new Thickness(0, 5, 0, 0), ToolTip = Tooltip(ev) };
        var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = EventBrush(ev), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Left);
        g.Children.Add(dot);
        var t = new TextBlock { Text = when, Width = showDay ? 96 : 62, Foreground = Brush("AccentSoft"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(t, Dock.Left);
        g.Children.Add(t);
        g.Children.Add(new TextBlock { Text = ev.Title, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush("Ink") });
        return g;
    }

    /// <summary>A cor da agenda do Google (ou âmbar para o link iCal).</summary>
    private Brush EventBrush(AgendaEvent? ev)
    {
        if (ev?.Color is { Length: > 0 } hex)
            try { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; } catch { }
        return Brush("Warm");
    }

    private static string? Tooltip(AgendaEvent ev)
    {
        var parts = new List<string>();
        if (ev.Calendar.Length > 0) parts.Add(ev.Calendar);
        if (!ev.AllDay) parts.Add($"{ev.Start:HH:mm} – {ev.End:HH:mm}");
        if (ev.Location.Length > 0) parts.Add(ev.Location);
        if (ev.Description.Length > 0) parts.Add(ev.Description.Length > 300 ? ev.Description[..300] + "…" : ev.Description);
        return parts.Count == 0 ? null : string.Join("\n", parts);
    }

    private async Task RefreshAgendaAsync(bool force = false)
    {
        if (_agenda is null) return;
        if (!await _agenda.RefreshAsync(force)) return;
        if (_cal?.Popup.IsOpen == true) ShowMonth(_calMonthShown);
        UpdateEventHighlight();
    }

    /// <summary>10 min antes de um evento, a hora da barra fica em âmbar e o tooltip diz o que vem.</summary>
    private void UpdateEventHighlight()
    {
        var ev = _agenda?.StartingWithin(TimeSpan.FromMinutes(10));
        ClockText.Foreground = Brush(ev is null ? "Ink" : "Warm");
        ClockButton.ToolTip = ev is null || _cal?.Popup.IsOpen == true ? (_cal?.Popup.IsOpen == true ? null : "Calendário")
            : $"Em {Math.Max(1, (int)Math.Ceiling((ev.Start - DateTime.Now).TotalMinutes))} min: {ev.Title}";
    }

    // ---------------- notificações ----------------

    private HoverPopup? _notif;
    private StackPanel? _notifList;

    private async Task UpdateBellAsync()
    {
        if (_notifs is null) return;
        if (!_notifs.Allowed) await _notifs.GetAsync(withIcons: false); // pede a permissão uma vez
        int n = await _notifs.CountAsync();
        BellBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        BellCount.Text = n > 9 ? "9+" : n.ToString();
        BellButton.ToolTip = _notif?.Popup.IsOpen == true ? null : n == 0 ? "Notificações" : $"{n} notificaç{(n == 1 ? "ão" : "ões")}";
    }

    private async void OpenNotifications()
    {
        if (_notifs is null) return;
        if (_notif is null)
        {
            var root = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var clear = TextButton("Limpar", () =>
            {
                _notifs.ClearAll();
                _ = FillNotificationsAsync();
                _ = UpdateBellAsync();
            });
            DockPanel.SetDock(clear, Dock.Right);
            head.Children.Add(clear);
            head.Children.Add(new TextBlock { Text = "Notificações", FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("Ink") });
            root.Children.Add(head);

            _notifList = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                Content = _notifList, MaxHeight = 420,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false,
            });

            root.Children.Add(new Border { Height = 1, Background = Brush("Edge"), Margin = new Thickness(0, 8, 0, 4) });
            root.Children.Add(TextButton("Configurações de notificação", () => Run("ms-settings:notifications")));
            _notif = MakePopup(BellButton, PopupPanel(340, root), 500);
        }

        CloseOthers(_notif);
        Open(_notif);
        await FillNotificationsAsync();
    }

    private async Task FillNotificationsAsync()
    {
        var items = await _notifs!.GetAsync(withIcons: true);
        _notifList!.Children.Clear();

        if (!_notifs.Allowed)
        {
            _notifList.Children.Add(Soft("O Windows não deixou o Cyl Win ler as notificações."));
            _notifList.Children.Add(TextButton("Abrir permissões", () => Run("ms-settings:privacy-notifications")));
            return;
        }
        if (items.Count == 0)
        {
            _notifList.Children.Add(Soft("Nenhuma notificação."));
            return;
        }
        foreach (var n in items) _notifList.Children.Add(NotificationItem(n));
    }

    private UIElement NotificationItem(CylNotification n)
    {
        // linha 1: ícone · app ........ quando
        var top = new DockPanel();
        UIElement pic = n.Icon is not null
            ? new Image { Source = n.Icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) }
            : new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 13, Text = "", Margin = new Thickness(0, 0, 8, 0), Foreground = Brush("InkSoft") };
        DockPanel.SetDock(pic, Dock.Left);
        var when = new TextBlock { Text = Relative(n.When), FontSize = 11, Foreground = Brush("InkSoft"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(when, Dock.Right);
        top.Children.Add(pic);
        top.Children.Add(when);
        top.Children.Add(new TextBlock { Text = n.App, FontSize = 11, Foreground = Brush("InkSoft"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var title = new TextBlock
        {
            Text = n.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(24, 2, 0, 0), Foreground = Brush("Ink"),
        };

        // expandido: texto completo + Abrir / Dispensar
        var more = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(24, 4, 0, 0) };
        if (n.Body.Length > 0)
            more.Children.Add(new TextBlock { Text = n.Body, TextWrapping = TextWrapping.Wrap, Foreground = Brush("InkSoft"), Margin = new Thickness(0, 0, 0, 6) });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-6, 0, 0, 0) };
        Border? card = null;
        actions.Children.Add(TextButton("Abrir", () => { WinNotifications.Open(n); Close(_notif!); }));
        actions.Children.Add(TextButton("Dispensar", () =>
        {
            _notifs!.Remove(n.Id);
            if (card is not null) _notifList!.Children.Remove(card);
            if (_notifList!.Children.Count == 0) _notifList.Children.Add(Soft("Nenhuma notificação."));
            _ = UpdateBellAsync();
        }));
        more.Children.Add(actions);

        var stack = new StackPanel();
        stack.Children.Add(top);
        stack.Children.Add(title);
        stack.Children.Add(more);

        card = new Border
        {
            Child = stack, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(-8, 2, -8, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand,
        };
        card.MouseEnter += (_, _) => card.Background = Brush("Hover");
        card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInside<Button>(d)) return; // clique num botão
            bool open = more.Visibility == Visibility.Visible;
            more.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            title.TextTrimming = open ? TextTrimming.CharacterEllipsis : TextTrimming.None;
            title.TextWrapping = open ? TextWrapping.NoWrap : TextWrapping.Wrap;
        };
        return card;
    }

    private static bool IsInside<T>(DependencyObject d) where T : DependencyObject
    {
        for (var x = d; x is not null; x = x is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is T) return true;
        return false;
    }

    private static string Relative(DateTime when)
    {
        var span = DateTime.Now - when;
        if (span.TotalMinutes < 1) return "agora";
        if (span.TotalMinutes < 60) return $"há {(int)span.TotalMinutes} min";
        if (when.Date == DateTime.Today) return $"há {(int)span.TotalHours} h";
        if (when.Date == DateTime.Today.AddDays(-1)) return "ontem";
        return when.ToString("d MMM", PtBr).Replace(".", "");
    }

    // ---------------- peças comuns ----------------

    private Brush Brush(string key) => (Brush)FindResource(key);

    private TextBlock Soft(string text, double size = 12) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brush("InkSoft"), FontSize = size, Margin = new Thickness(0, 5, 0, 0),
    };

    private Button IconButton(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Style = (Style)FindResource("SmallButton"), ToolTip = tip,
            Content = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 11, Text = glyph },
        };
        b.Click += (_, _) => click();
        return b;
    }

    private Button TextButton(string text, Action click)
    {
        var b = new Button
        {
            Style = (Style)FindResource("SmallButton"),
            Content = new TextBlock { Text = text, FontSize = 12, Foreground = Brush("AccentSoft") },
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], PtBr) + s[1..];
}
