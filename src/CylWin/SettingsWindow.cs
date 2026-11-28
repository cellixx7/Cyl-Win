using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// A tela de configurações do Cyl Win (engrenagem da barra ou menu do botão direito). Tudo o que
/// antes só mudava no config.json: tempos, larguras, fixar, cor de destaque, ícone de rede e a
/// cidade do clima. Cada mudança vale na hora e fica salva; as chaves que a tela não mostra
/// continuam no arquivo (o Config grava chave por chave).
/// </summary>
internal sealed class SettingsWindow : GlassSurface
{
    private static SettingsWindow? _open;

    /// <summary>Abre a tela (ou traz para a frente, se já estiver aberta).</summary>
    public static void Open(TopBar bar)
    {
        if (_open is { } w) { w.Activate(); return; }
        _open = new SettingsWindow(bar);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
        _open.Activate();
    }

    private const double PanelWidth = 460;
    private const int DelayDefault = 300, DelayMax = 1500, DelayStep = 50;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly Regex HexRx = new("^#?[0-9A-Fa-f]{6}$");

    /// <summary>As cores prontas (Tokens.xaml, "C.Preset.*") e o nome de cada uma.</summary>
    private static readonly (string key, string name)[] Presets =
    {
        ("Preset.Roxo", "Roxo (padrão)"), ("Preset.Indigo", "Índigo"), ("Preset.Azul", "Azul"),
        ("Preset.Verde", "Verde"), ("Preset.Rosa", "Rosa"), ("Preset.Ambar", "Âmbar"),
    };

    private readonly TopBar _bar;
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<string, DispatcherTimer> _later = new();
    private int _searchId;

    internal SettingsWindow(TopBar bar)
    {
        _bar = bar;
        Title = "Configurações do Cyl Win";
        SizeToContent = SizeToContent.Height;
        Width = PanelWidth;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // cabeçalho: engrenagem, título e fechar (arrasta a janela por ele)
        var head = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, Theme.Space3) };
        var close = new IconButton("X", 16, "Fechar");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
        head.Children.Add(close);
        var gear = LineIcon.Of("Engrenagem", 18);
        gear.Foreground = Theme.Brush("AccentSoft");
        gear.Margin = new Thickness(0, 0, Theme.Space2 + 2, 0);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "Configurações do Cyl Win", FontWeight = FontWeights.Bold, FontSize = Theme.TextTitle });
        titles.Children.Add(new TextBlock { Text = "Tudo muda na hora e fica salvo.", FontSize = Theme.TextSmall, Foreground = Theme.Brush("TextSoft") });
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { gear, titles } });
        head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };

        // a barra de rolagem do Windows destoa do vidro: fica escondida e a roda do mouse rola
        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false, MaxHeight = Math.Max(320, SystemParameters.PrimaryScreenHeight * 0.78),
        };
        Build();

        var body = new DockPanel();
        DockPanel.SetDock(head, System.Windows.Controls.Dock.Top);
        body.Children.Add(head);
        body.Children.Add(_scroll);
        Content = new GlassBorder { Elevated = true, Padding = new Thickness(Theme.Space4 + 4, Theme.Space4, Theme.Space4 + 4, Theme.Space4), Child = body };

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => { foreach (var t in _later.Values) { t.Stop(); } FlushLater(); };
    }

    /// <summary>Monta (ou remonta, depois de "Voltar ao padrão") as seções, sem perder a rolagem.</summary>
    private void Build()
    {
        double offset = _scroll.VerticalOffset;
        var list = new StackPanel { Margin = new Thickness(0, 0, Theme.Space1, 0) };
        list.Children.Add(BarSection());
        list.Children.Add(DockSection());
        list.Children.Add(LookSection());
        list.Children.Add(NetworkSection());
        list.Children.Add(WeatherSection());
        _scroll.Content = list;
        _scroll.ScrollToVerticalOffset(offset);
    }

    // ---------------- seções ----------------

    private FrameworkElement BarSection()
    {
        var card = new StackPanel();
        card.Children.Add(SliderRow("Tempo para a barra aparecer",
            "Quanto tempo o mouse fica no alto da tela antes de a barra descer. Vale também para a dock, na borda de baixo.",
            0, DelayMax, DelayStep, ReadDelay("revealDelayMs"), Ms,
            v => Later("reveal", () => _bar.ApplyRevealDelay((int)v))));
        card.Children.Add(SliderRow("Tempo para abrir os painéis",
            "Quanto tempo o mouse fica parado em Sistema, volume, clima e outros antes de o painel abrir. O clique abre na hora.",
            0, DelayMax, DelayStep, ReadDelay("hoverDelayMs"), Ms,
            v => Later("hover", () => _bar.ApplyHoverDelay((int)v))));
        double min = TopBar.BarMinWidth, max = Math.Max(min + 10, TopBar.BarMaxWidth);
        card.Children.Add(SliderRow("Largura da barra",
            "Também dá para esticar a barra pelas bordas.",
            min, max, 10, Math.Clamp(Config.BarWidth ?? TopBar.BarDefaultWidth, min, max), v => $"{v:0} px",
            v => { _bar.ApplyBarWidth(v, save: false); Later("barWidth", () => _bar.ApplyBarWidth(v)); }));
        card.Children.Add(ChoiceRow("Fixar a barra",
            "Fixada, a barra e a dock ficam sempre à vista, sem esconder.",
            new[] { (false, "Esconder sozinha"), (true, "Sempre à vista") }, Config.Pinned, _bar.ApplyPinned));

        return Section("Barra", card, () =>
        {
            CancelLater("reveal", "hover", "barWidth");
            _bar.ApplyRevealDelay(DelayDefault);
            _bar.ApplyHoverDelay(DelayDefault);
            _bar.ApplyBarWidth(null);
            _bar.ApplyPinned(false);
        });
    }

    private FrameworkElement DockSection()
    {
        var dock = _bar.DockWindow;
        var (min, max) = dock?.WidthRange() ?? (300, SystemParameters.PrimaryScreenWidth - 16);
        max = Math.Max(min + 10, max);
        double value = Math.Clamp(Config.DockWidth ?? min, min, max);
        var card = new StackPanel();
        card.Children.Add(SliderRow("Largura da dock",
            "No mínimo, a dock fica do tamanho dos ícones. Também dá para esticar pelas bordas dela.",
            min, max, 10, value, v => v <= min + 4 ? "Do tamanho dos ícones" : $"{v:0} px",
            v =>
            {
                double? w = v <= min + 4 ? null : v; // voltou ao mínimo: segue o conteúdo
                dock?.ApplyWidth(w, save: false);
                Later("dockWidth", () => { if (dock is not null) dock.ApplyWidth(w); else Config.DockWidth = w; });
            }));
        void Corner(bool on) { if (dock is not null) dock.ApplyDesktopCorner(on); else Config.Put("showDesktopCorner", on); }
        card.Children.Add(ChoiceRow("Cantinho “Mostrar a área de trabalho”",
            "Uma faixa fininha no canto de baixo à direita da tela, como na barra do Windows. Um clique esconde todas as janelas; outro clique traz de volta.",
            new[] { (true, "Ligado"), (false, "Desligado") }, Config.ShowDesktopCorner, Corner));
        return Section("Dock", card, () =>
        {
            CancelLater("dockWidth");
            if (dock is not null) dock.ApplyWidth(null); else Config.DockWidth = null;
            Corner(true);
        });
    }

    private FrameworkElement LookSection()
    {
        var card = new StackPanel();
        card.Children.Add(Label("Cor de destaque",
            "Aparece nos botões, nas barras de progresso, nas bordas que acendem e no monitor do Claude Code."));

        var swatches = new WrapPanel { Margin = new Thickness(0, Theme.Space2, 0, 0) };
        var rings = new List<(Border ring, Color color)>();
        var hexBox = new TextBox
        {
            Background = Brushes.Transparent, Foreground = Theme.Brush("Text"), CaretBrush = Theme.Brush("Text"),
            BorderThickness = new Thickness(0), FontFamily = Theme.MonoFont, FontSize = Theme.TextBody, MaxLength = 7,
            VerticalContentAlignment = VerticalAlignment.Center, SelectionBrush = Theme.Brush("Accent"),
        };
        var hexNote = new TextBlock { FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"), Margin = new Thickness(0, Theme.Space1, 0, 0), TextWrapping = TextWrapping.Wrap };
        bool syncing = false;

        Color Current() => Config.Str("accent") is { } s && HexRx.IsMatch(s.Trim()) && Theme.TryColor(Norm(s), out var c) ? c : Theme.Color("Accent");
        void Paint()
        {
            var cur = Current();
            foreach (var (ring, color) in rings)
                ring.BorderBrush = Same(color, cur) ? Theme.Brush("Text") : Brushes.Transparent;
        }
        void Pick(Color c, bool fromBox)
        {
            Theme.SetAccent(c);
            Config.Put("accent", Theme.Hex(c));
            Paint();
            if (!fromBox) { syncing = true; hexBox.Text = Theme.Hex(c); syncing = false; }
            hexNote.Text = "";
        }

        foreach (var (key, name) in Presets)
        {
            var color = Theme.Color(key);
            var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(Theme.RadiusItem - 2), Background = new SolidColorBrush(color) };
            var ring = new Border
            {
                Child = dot, Padding = new Thickness(2), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(Theme.RadiusItem + 2),
                Margin = new Thickness(0, 0, Theme.Space2, 0), Cursor = Cursors.Hand, ToolTip = name, Background = Brushes.Transparent,
            };
            ring.MouseLeftButtonUp += (_, _) => Pick(color, fromBox: false);
            rings.Add((ring, color));
            swatches.Children.Add(ring);
        }
        card.Children.Add(swatches);

        card.Children.Add(new TextBlock { Text = "Outra cor (código de 6 dígitos)", Style = (Style)FindResource("RowKey"), Margin = new Thickness(0, Theme.Space3, 0, Theme.Space1) });
        hexBox.Text = Theme.Hex(Current());
        hexBox.TextChanged += (_, _) =>
        {
            if (syncing) return;
            string t = hexBox.Text.Trim();
            if (HexRx.IsMatch(t) && Theme.TryColor(Norm(t), out var c)) Pick(c, fromBox: true);
            else hexNote.Text = t.Length == 0 ? "" : $"Use # e 6 letras ou números de 0 a 9 e A a F, como {Theme.Hex(Theme.Color("Accent"))}.";
        };
        var swatchBox = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), Background = Theme.Brush("Accent"), Margin = new Thickness(0, 0, Theme.Space2, 0) };
        var boxRow = new DockPanel();
        DockPanel.SetDock(swatchBox, System.Windows.Controls.Dock.Left);
        boxRow.Children.Add(swatchBox);
        boxRow.Children.Add(hexBox);
        card.Children.Add(new Border
        {
            Background = Theme.Brush("Fill"), CornerRadius = new CornerRadius(Theme.RadiusItem), Padding = new Thickness(10, 6, 10, 6),
            Width = 160, HorizontalAlignment = HorizontalAlignment.Left, Child = boxRow,
        });
        card.Children.Add(hexNote);
        Paint();

        return Section("Aparência", card, () =>
        {
            Theme.SetAccent(null);
            Config.Put("accent", null);
        });
    }

    private FrameworkElement NetworkSection()
    {
        bool show = Config.Bool("showNetworkIcon") ?? false;
        var card = ChoiceRow("Ícone de rede na barra",
            "Mostra Wi-Fi ou internet a cabo e fica apagado quando a conexão cai. Clicando nele, abre a rede do Windows.",
            new[] { (false, "Esconder"), (true, "Mostrar") }, show, _bar.ApplyNetworkIcon);
        return Section("Rede", card, () => _bar.ApplyNetworkIcon(false));
    }

    private FrameworkElement WeatherSection()
    {
        var card = new StackPanel();
        card.Children.Add(Label("Cidade do clima", "Digite o nome da cidade e escolha na lista. A previsão muda na hora."));
        var now = new TextBlock { FontSize = Theme.TextSmall, Margin = new Thickness(0, Theme.Space2, 0, 0) };
        void ShowNow() => now.Text = $"Agora: {Config.WeatherPlace}";
        ShowNow();
        card.Children.Add(now);

        var box = new TextBox
        {
            Background = Brushes.Transparent, Foreground = Theme.Brush("Text"), CaretBrush = Theme.Brush("Text"),
            BorderThickness = new Thickness(0), FontSize = Theme.TextBody, VerticalContentAlignment = VerticalAlignment.Center,
            SelectionBrush = Theme.Brush("Accent"),
        };
        var hint = new TextBlock { Text = "Buscar cidade…", Foreground = Theme.Brush("TextSoft"), Opacity = 0.7, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        var icon = LineIcon.Of("Search", 14);
        icon.Foreground = Theme.Brush("TextSoft");
        icon.Margin = new Thickness(0, 0, Theme.Space2, 0);
        var go = new Button { Style = (Style)FindResource("DialogButton"), Content = "Buscar", Height = 30, MinWidth = 80, Margin = new Thickness(Theme.Space2, 0, 0, 0) };
        var field = new DockPanel();
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        field.Children.Add(icon);
        field.Children.Add(new Grid { Children = { hint, box } });
        var row = new DockPanel { Margin = new Thickness(0, Theme.Space2, 0, 0) };
        DockPanel.SetDock(go, System.Windows.Controls.Dock.Right);
        row.Children.Add(go);
        row.Children.Add(new Border { Background = Theme.Brush("Fill"), CornerRadius = new CornerRadius(Theme.RadiusItem), Padding = new Thickness(10, 6, 10, 6), Child = field });
        card.Children.Add(row);

        var status = new TextBlock { FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, Theme.Space1, 0, 0) };
        var results = new StackPanel { Margin = new Thickness(0, Theme.Space1, 0, 0) };
        card.Children.Add(status);
        card.Children.Add(results);

        async void Search()
        {
            string q = box.Text.Trim();
            if (q.Length < 2) { status.Text = "Digite pelo menos 2 letras do nome da cidade."; return; }
            int id = ++_searchId;
            status.Text = "Buscando…";
            results.Children.Clear();
            List<Place> found;
            try { found = await Geocode(q); }
            catch
            {
                if (id == _searchId) status.Text = "Não deu para buscar agora. Confira a internet e tente de novo.";
                return;
            }
            if (id != _searchId) return; // chegou a resposta de uma busca antiga
            status.Text = found.Count == 0 ? "Nenhuma cidade com esse nome. Tente escrever de outro jeito." : "Escolha a cidade:";
            foreach (var p in found)
            {
                var item = new Button { Style = (Style)FindResource("DialogButton"), HorizontalContentAlignment = HorizontalAlignment.Left, Height = double.NaN, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, Theme.Space1, 0, 0) };
                var text = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
                text.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold });
                if (p.Region.Length > 0) text.Children.Add(new TextBlock { Text = p.Region, FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft") });
                item.Content = text;
                item.Click += (_, _) =>
                {
                    _bar.ApplyWeatherPlace(p.Name, p.Lat, p.Lon);
                    ShowNow();
                    results.Children.Clear();
                    box.Text = "";
                    status.Text = $"Pronto: o clima agora é de {p.Name}.";
                };
                results.Children.Add(item);
            }
        }
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Search(); } };
        go.Click += (_, _) => Search();

        return Section("Clima", card, () => _bar.ApplyWeatherPlace(null, null, null));
    }

    // ---------------- busca de cidade (Open-Meteo, grátis e sem chave) ----------------

    private sealed record Place(string Name, string Region, double Lat, double Lon);

    private static async Task<List<Place>> Geocode(string name)
    {
        string url = "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(name) + "&count=5&language=pt&format=json";
        string json = await Http.GetStringAsync(url);
        var list = new List<Place>();
        if (JsonNode.Parse(json)?["results"] is not JsonArray arr) return list;
        foreach (var r in arr.OfType<JsonObject>())
        {
            string? n = r["name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(n) || r["latitude"] is null || r["longitude"] is null) continue;
            var region = new[] { r["admin1"]?.GetValue<string>(), r["country"]?.GetValue<string>() }
                .Where(s => !string.IsNullOrWhiteSpace(s) && s != n);
            list.Add(new Place(n, string.Join(" · ", region), r["latitude"]!.GetValue<double>(), r["longitude"]!.GetValue<double>()));
        }
        return list;
    }

    // ---------------- peças ----------------

    /// <summary>Título da seção, o "Voltar ao padrão" e o cartão com as opções.</summary>
    private FrameworkElement Section(string title, FrameworkElement content, Action reset)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, Theme.Space4) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, Theme.Space2) };
        var back = new Button { Style = (Style)FindResource("SmallButton"), ToolTip = $"Volta as opções de “{title}” ao que vem de fábrica" };
        var restore = LineIcon.Of("Restart", 13);
        restore.Margin = new Thickness(0, 0, 6, 0);
        back.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { restore, new TextBlock { Text = "Voltar ao padrão", FontSize = Theme.TextSmall, VerticalAlignment = VerticalAlignment.Center } } };
        back.Click += (_, _) => { reset(); Build(); };
        DockPanel.SetDock(back, System.Windows.Controls.Dock.Right);
        head.Children.Add(back);
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = Theme.TextStrong, VerticalAlignment = VerticalAlignment.Center });
        box.Children.Add(head);
        box.Children.Add(new Card { Child = content });
        return box;
    }

    private static FrameworkElement Label(string title, string help)
    {
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = Theme.TextBody });
        s.Children.Add(new TextBlock { Text = help, FontSize = Theme.TextCaption, Foreground = Theme.Brush("TextSoft"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        return s;
    }

    /// <summary>Uma opção com régua: título, explicação, o valor à direita e a régua embaixo.</summary>
    private FrameworkElement SliderRow(string title, string help, double min, double max, double step, double value, Func<double, string> show, Action<double> changed)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, Theme.Space3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(Label(title, help));
        var val = new TextBlock
        {
            FontFamily = Theme.MonoFont, FontSize = Theme.TextSmall, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("AccentSoft"),
            Margin = new Thickness(Theme.Space3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Text = show(value),
        };
        Grid.SetColumn(val, 1);
        grid.Children.Add(val);
        var slider = new Slider
        {
            Style = (Style)FindResource("CylSlider"), Minimum = min, Maximum = max, Value = value,
            SmallChange = step, LargeChange = step * 4, TickFrequency = step, IsSnapToTickEnabled = true, Margin = new Thickness(0, Theme.Space2, 0, 0),
        };
        slider.ValueChanged += (_, e) => { val.Text = show(e.NewValue); changed(e.NewValue); };
        Grid.SetRow(slider, 1);
        Grid.SetColumnSpan(slider, 2);
        grid.Children.Add(slider);
        return grid;
    }

    /// <summary>Uma opção de escolha (botões lado a lado, o escolhido em destaque).</summary>
    private FrameworkElement ChoiceRow<T>(string title, string help, (T value, string label)[] options, T current, Action<T> set)
    {
        var s = new StackPanel { Margin = new Thickness(0, 0, 0, Theme.Space1) };
        s.Children.Add(Label(title, help));
        var row = new WrapPanel { Margin = new Thickness(0, Theme.Space2, 0, 0) };
        var buttons = new List<(Button b, T v)>();
        T cur = current;
        void Paint()
        {
            foreach (var (b, v) in buttons)
            {
                bool on = EqualityComparer<T>.Default.Equals(v, cur);
                b.Background = Theme.Brush(on ? "AccentFill" : "Fill");
                b.BorderBrush = on ? Theme.Brush("AccentLine") : Brushes.Transparent;
            }
        }
        foreach (var (value, label) in options)
        {
            var b = new Button
            {
                Style = (Style)FindResource("DialogButton"), Content = label, Height = 28, MinWidth = 0, Focusable = false,
                Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, Theme.Space2, 0), FontSize = Theme.TextSmall,
            };
            b.Click += (_, _) => { cur = value; set(value); Paint(); };
            buttons.Add((b, value));
            row.Children.Add(b);
        }
        Paint();
        s.Children.Add(row);
        return s;
    }

    // ---------------- ajudantes ----------------

    private static string Ms(double v) => v <= 0 ? "Na hora" : $"{v:0} ms";

    private static double ReadDelay(string key) => Math.Clamp(Config.Num(key) ?? DelayDefault, 0, DelayMax);

    private static string Norm(string hex) => "#" + hex.Trim().TrimStart('#');

    private static bool Same(Color a, Color b) => a.R == b.R && a.G == b.G && a.B == b.B;

    /// <summary>Grava só quando a régua para de mexer (sem escrever o arquivo a cada pixel).</summary>
    private void Later(string key, Action save)
    {
        if (!_later.TryGetValue(key, out var t))
        {
            t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            t.Tick += (_, _) => { t.Stop(); (t.Tag as Action)?.Invoke(); t.Tag = null; };
            _later[key] = t;
        }
        t.Stop();
        t.Tag = save;
        t.Start();
    }

    private void CancelLater(params string[] keys)
    {
        foreach (var k in keys) if (_later.TryGetValue(k, out var t)) { t.Stop(); t.Tag = null; }
    }

    /// <summary>Fechou a janela no meio de um arrasto: grava o que ficou pendente.</summary>
    private void FlushLater()
    {
        foreach (var t in _later.Values) { (t.Tag as Action)?.Invoke(); t.Tag = null; }
    }
}
