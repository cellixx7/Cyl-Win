using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace CylWin;

/// <summary>
/// O clima numa caixinha de vidro à parte, colada à direita da barra. Ela desce e sobe com a
/// barra (com o mesmo brilho), acompanha a largura e some em tela cheia. Hover de 0,3 s abre
/// os detalhes: agora, as próximas horas e os próximos 5 dias.
/// </summary>
public partial class TopBar
{
    private Weather? _weather;
    private WeatherBox? _box;
    private RevealGlow? _boxGlow;
    private HoverPopup? _weatherPopup;

    private bool BoxOn => _box is not null && _box.IsVisible;
    private double BoxSpace => BoxOn ? _box!.ActualWidth + WeatherBox.Gap : 0;

    private void SetupWeather()
    {
        _weather = new Weather();
        _weather.LoadCache();
        _box = new WeatherBox(Height);
        _box.SizeChanged += (_, _) => PlaceBox();
        HoverOpen(_box.Button, OpenWeatherPopup);
        _box.Button.Click += (_, _) => OpenWeatherPopup();
        UpdateWeatherBox();
        _ = RefreshWeatherAsync();
    }

    private async Task RefreshWeatherAsync(bool force = false)
    {
        if (_weather is null) return;
        if (await _weather.RefreshAsync(force)) UpdateWeatherBox();
    }

    private void UpdateWeatherBox()
    {
        if (_weather is null || _box is null) return;
        if (!_weather.HasData) { _box.Hide(); _boxGlow?.Hide(); return; }
        _box.SetWeather(Weather.Symbol(_weather.Code, _weather.IsDay), $"{Math.Round(_weather.Temp):0}°");
        _box.Button.ToolTip = null;
        if (!_box.IsVisible)
        {
            _box.SetTop(_shown ? ShownTop : -Height - 4);
            _box.Show();
            if (_shown) GlowHold();
        }
        PlaceBox();
        if (_weatherPopup?.Popup.IsOpen == true) FillWeatherPopup();
    }

    /// <summary>A barra mudou de largura (ou a caixinha de tamanho): reposiciona a caixinha e o brilho dela.</summary>
    private void PlaceBox()
    {
        if (_box is null || !_box.IsVisible) return;
        // a barra não pode empurrar a caixinha para fora da tela
        if (Width > MaxBarWidth) { SetBarWidth(MaxBarWidth); return; }
        _box.Left = Left + Width + WeatherBox.Gap;
        if (_boxGlow is not null) { _boxGlow.Width = _box!.ActualWidth; _boxGlow.Left = _box.Left; }
    }

    // ---------------- o brilho do topo, da barra e da caixinha juntos ----------------

    private void GlowCharge()
    {
        _glow ??= new RevealGlow(Width);
        _glow.Charge(Left, _revealDelayMs);
        if (BoxOn)
        {
            _boxGlow ??= new RevealGlow(_box!.ActualWidth);
            _boxGlow.Width = _box!.ActualWidth;
            _boxGlow.Charge(_box.Left, _revealDelayMs);
        }
    }

    private void GlowHold()
    {
        _glow ??= new RevealGlow(Width);
        _glow.Hold(Left, new WindowInteropHelper(this).Handle);
        if (BoxOn)
        {
            _boxGlow ??= new RevealGlow(_box!.ActualWidth);
            _boxGlow.Width = _box!.ActualWidth;
            _boxGlow.Hold(_box.Left, new WindowInteropHelper(_box).Handle);
        }
    }

    private void GlowFadeOut()
    {
        _glow?.FadeOut();
        _boxGlow?.FadeOut();
    }

    // ---------------- o modal do clima ----------------

    private void OpenWeatherPopup()
    {
        if (_box is null || _weather is null || !_weather.HasData) return;
        if (_weatherPopup is null)
        {
            var panel = PopupPanel(320, new StackPanel());
            _weatherPopup = MakePopup(_box.Button, panel, 300);
        }
        if (_weatherPopup.Popup.IsOpen) return;
        FillWeatherPopup();
        CloseOthers(_weatherPopup);
        Open(_weatherPopup);
        _ = RefreshWeatherAsync(); // abriu e já passou dos 15 min: atualiza
    }

    private void FillWeatherPopup()
    {
        var w = _weather!;
        var root = (StackPanel)_weatherPopup!.Panel.Child;
        root.Children.Clear();
        var soft = Brush("InkSoft");
        var symbol = new FontFamily("Segoe UI Symbol");
        static string T(double v) => $"{Math.Round(v):0}°";

        // cabeçalho: lugar e quando atualizou
        var head = new DockPanel();
        var when = new TextBlock
        {
            Text = w.Updated is { } u ? (DateTime.Now - u < TimeSpan.FromMinutes(1) ? "agora" : $"às {u:HH:mm}") : "",
            Foreground = soft, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(when, Dock.Right);
        head.Children.Add(when);
        head.Children.Add(new TextBlock { Text = Config.WeatherPlace, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        root.Children.Add(head);

        // agora: ícone grande, temperatura e condição
        var now = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 2) };
        now.Children.Add(new TextBlock { Text = Weather.Symbol(w.Code, w.IsDay), FontFamily = symbol, FontSize = 34, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        now.Children.Add(new TextBlock { Text = T(w.Temp), FontSize = 32, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        var cond = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        cond.Children.Add(new TextBlock { Text = Weather.Describe(w.Code), FontWeight = FontWeights.SemiBold });
        cond.Children.Add(new TextBlock { Text = $"Mín {T(w.Min)}  ·  Máx {T(w.Max)}", Foreground = soft, FontSize = 12 });
        now.Children.Add(cond);
        root.Children.Add(now);

        // detalhes em duas colunas
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 0) };
        void Detail(string key, string value)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 4, 8, 0) };
            sp.Children.Add(new TextBlock { Text = key, Style = (Style)FindResource("RowKey") });
            sp.Children.Add(new TextBlock { Text = value, FontWeight = FontWeights.SemiBold });
            grid.Children.Add(sp);
        }
        Detail("SENSAÇÃO", T(w.FeelsLike));
        Detail("UMIDADE", $"{w.Humidity}%");
        Detail("CHANCE DE CHUVA", $"{w.RainChance}%");
        Detail("VENTO", $"{Math.Round(w.Wind):0} km/h");
        root.Children.Add(grid);

        // próximas horas
        if (w.Next.Count > 0)
        {
            root.Children.Add(WeatherSep());
            root.Children.Add(Caption("PRÓXIMAS HORAS"));
            var hours = new UniformGrid { Columns = w.Next.Count, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var h in w.Next)
            {
                var col = new StackPanel();
                col.Children.Add(Center(new TextBlock { Text = h.Time.ToString("HH'h'"), Foreground = soft, FontSize = 11 }));
                col.Children.Add(Center(new TextBlock { Text = Weather.Symbol(h.Code, Weather.DayHour(h.Time)), FontFamily = symbol, FontSize = 16, Margin = new Thickness(0, 2, 0, 2) }));
                col.Children.Add(Center(new TextBlock { Text = T(h.Temp), FontWeight = FontWeights.SemiBold }));
                col.Children.Add(Center(new TextBlock { Text = $"{h.RainChance}%", Foreground = Brush("AccentSoft"), FontSize = 11 }));
                hours.Children.Add(col);
            }
            root.Children.Add(hours);
        }

        // próximos dias
        if (w.Days.Count > 0)
        {
            root.Children.Add(WeatherSep());
            root.Children.Add(Caption("PRÓXIMOS DIAS"));
            foreach (var d in w.Days)
            {
                var row = new Grid { Margin = new Thickness(0, 5, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
                string name = d.Date.Date == DateTime.Today.AddDays(1) ? "Amanhã" : PtBr.TextInfo.ToTitleCase(d.Date.ToString("dddd", PtBr));
                var cells = new UIElement[]
                {
                    new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = Weather.Symbol(d.Code, true), FontFamily = symbol, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = $"{d.RainChance}%", Foreground = Brush("AccentSoft"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = $"{T(d.Min)} / {T(d.Max)}", FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center },
                };
                for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); row.Children.Add(cells[i]); }
                root.Children.Add(row);
            }
        }

        root.Children.Add(new TextBlock { Text = "Dados: Open-Meteo", Foreground = soft, FontSize = 10, Opacity = 0.7, Margin = new Thickness(0, 10, 0, 0) });
    }

    private Border WeatherSep() => new() { Height = 1, Background = Brush("Edge"), Margin = new Thickness(0, 10, 0, 2) };

    private static TextBlock Center(TextBlock tb) { tb.HorizontalAlignment = HorizontalAlignment.Center; return tb; }
}
