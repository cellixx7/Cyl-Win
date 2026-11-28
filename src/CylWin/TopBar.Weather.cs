using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace CylWin;

/// <summary>
/// O clima mora na ilha da direita, depois da hora: ícone, temperatura e a condição em uma
/// palavra ("Nublado"). Hover de 0,3 s abre os detalhes: agora, as próximas horas e os próximos 5 dias.
/// </summary>
public partial class TopBar
{
    private Weather? _weather;
    private HoverPopup? _weatherPopup;

    private void SetupWeather()
    {
        _weather = new Weather();
        _weather.LoadCache();
        HoverOpen(WeatherButton, OpenWeatherPopup);
        WeatherButton.Click += (_, _) => OpenWeatherPopup();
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
        if (_weather is null) return;
        if (_weather.HasData)
        {
            WeatherIcon.Data = LineIcon.Geometry(Weather.Icon(_weather.Code, _weather.IsDay));
            WeatherTemp.Text = $"{Math.Round(_weather.Temp):0}°";
            WeatherDesc.Text = ShortCondition(_weather.Code);
        }
        FitBar();
        if (_weatherPopup?.Popup.IsOpen == true) FillWeatherPopup();
    }

    /// <summary>A condição numa palavra só, para caber na barra.</summary>
    private static string ShortCondition(int code) => code switch
    {
        0 => "Limpo",
        1 or 2 => "Poucas nuvens",
        3 => "Nublado",
        45 or 48 => "Neblina",
        >= 51 and <= 57 => "Garoa",
        >= 61 and <= 67 or >= 80 and <= 82 => "Chuva",
        >= 71 and <= 77 or 85 or 86 => "Neve",
        >= 95 => "Trovoada",
        _ => "",
    };

    // ---------------- o brilho do topo ----------------

    private void GlowCharge()
    {
        _glow ??= new RevealGlow(Width);
        _glow.Charge(Left, _revealDelayMs);
    }

    private void GlowHold()
    {
        _glow ??= new RevealGlow(Width);
        _glow.Hold(Left, new WindowInteropHelper(this).Handle);
    }

    private void GlowFadeOut() => _glow?.FadeOut();

    // ---------------- o modal do clima ----------------

    private void OpenWeatherPopup()
    {
        if (_weather is null || !_weather.HasData) return;
        if (_weatherPopup is null)
        {
            var panel = PopupPanel(330, new StackPanel());
            _weatherPopup = MakePopup(WeatherButton, panel, 300);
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
        var soft = Brush("TextSoft");
        var mono = Theme.MonoFont;
        static string T(double v) => $"{Math.Round(v):0}°";

        // cabeçalho: lugar e quando atualizou
        var head = new DockPanel();
        var when = new TextBlock
        {
            Text = w.Updated is { } u ? (DateTime.Now - u < TimeSpan.FromMinutes(1) ? "atualizado agora" : $"atualizado às {u:HH:mm}") : "",
            Foreground = soft, FontSize = Theme.TextCaption, VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(when, Dock.Right);
        head.Children.Add(when);
        head.Children.Add(new TextBlock { Text = Config.WeatherPlace, FontWeight = FontWeights.Bold, FontSize = Theme.TextTitle });
        root.Children.Add(head);

        // agora: ícone grande, temperatura e condição
        var now = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 4) };
        var big = LineIcon.Of(Weather.Icon(w.Code, w.IsDay), 36);
        big.Margin = new Thickness(0, 0, 12, 0);
        big.Foreground = Brush("Accent");
        now.Children.Add(big);
        now.Children.Add(new TextBlock { Text = T(w.Temp), FontFamily = mono, FontSize = Theme.TextDisplay + 8, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        var cond = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        cond.Children.Add(new TextBlock { Text = Weather.Describe(w.Code), FontWeight = FontWeights.SemiBold });
        cond.Children.Add(new TextBlock { Text = $"mínima {T(w.Min)} · máxima {T(w.Max)}", Foreground = soft, FontSize = Theme.TextSmall });
        now.Children.Add(cond);
        root.Children.Add(now);

        // detalhes em cartões, dois por linha
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 8, -3, 0) };
        void Detail(string key, string value)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = key, FontSize = Theme.TextCaption, Foreground = soft });
            sp.Children.Add(new TextBlock { Text = value, FontFamily = mono, FontSize = Theme.TextStrong, FontWeight = FontWeights.SemiBold });
            grid.Children.Add(new Card { Child = sp, Margin = new Thickness(3), Padding = new Thickness(10, 8, 10, 8) });
        }
        Detail("Sensação térmica", T(w.FeelsLike));
        Detail("Umidade do ar", $"{w.Humidity}%");
        Detail("Chance de chuva", $"{w.RainChance}%");
        Detail("Vento", $"{Math.Round(w.Wind):0} km/h");
        root.Children.Add(grid);

        // próximas horas
        if (w.Next.Count > 0)
        {
            root.Children.Add(Section("Próximas horas"));
            var hours = new UniformGrid { Columns = w.Next.Count, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var h in w.Next)
            {
                var col = new StackPanel();
                col.Children.Add(Center(new TextBlock { Text = h.Time.ToString("HH'h'"), Foreground = soft, FontSize = Theme.TextCaption, FontFamily = mono }));
                var ic = LineIcon.Of(Weather.Icon(h.Code, Weather.DayHour(h.Time)), 18);
                ic.Margin = new Thickness(0, 4, 0, 4);
                col.Children.Add(ic);
                col.Children.Add(Center(new TextBlock { Text = T(h.Temp), FontWeight = FontWeights.SemiBold, FontFamily = mono }));
                col.Children.Add(Center(new TextBlock { Text = $"{h.RainChance}%", Foreground = Brush("AccentSoft"), FontSize = Theme.TextCaption, FontFamily = mono }));
                hours.Children.Add(col);
            }
            root.Children.Add(hours);
        }

        // próximos dias
        if (w.Days.Count > 0)
        {
            root.Children.Add(Section("Próximos dias"));
            foreach (var d in w.Days)
            {
                var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
                string name = d.Date.Date == DateTime.Today.AddDays(1) ? "Amanhã" : PtBr.TextInfo.ToTitleCase(d.Date.ToString("dddd", PtBr));
                var cells = new UIElement[]
                {
                    new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center },
                    LineIcon.Of(Weather.Icon(d.Code, true), 16),
                    new TextBlock { Text = $"{d.RainChance}%", Foreground = Brush("AccentSoft"), FontSize = Theme.TextSmall, FontFamily = mono, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = $"{T(d.Min)} / {T(d.Max)}", FontWeight = FontWeights.SemiBold, FontFamily = mono, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center },
                };
                for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); row.Children.Add(cells[i]); }
                root.Children.Add(row);
            }
        }

        root.Children.Add(new TextBlock { Text = "Dados: Open-Meteo", Foreground = Brush("TextFaint"), FontSize = Theme.TextCaption, Margin = new Thickness(0, 12, 0, 0) });
    }

    /// <summary>Título de uma seção dentro de um modal (12/600, secundário).</summary>
    private TextBlock Section(string text) => new()
    {
        Text = text, FontSize = Theme.TextSmall, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextSoft"), Margin = new Thickness(0, 14, 0, 0),
    };

    /// <summary>Linha divisória de 1px entre seções de um modal.</summary>
    private Border Divider() => new() { Height = 1, Background = Brush("Line"), Margin = new Thickness(0, 12, 0, 0) };

    private static TextBlock Center(TextBlock tb) { tb.HorizontalAlignment = HorizontalAlignment.Center; return tb; }
}
