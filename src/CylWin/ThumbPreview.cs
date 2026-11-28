using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace CylWin;

/// <summary>
/// A prévia de um app da dock: cartões de vidro com a miniatura AO VIVO de cada janela
/// (DwmRegisterThumbnail), o título e um X para fechar. Miniaturas do DWM não aparecem em
/// janelas "em camadas" (AllowsTransparency), então esta é uma janela comum com o vidro do DWM
/// por trás. As miniaturas são registradas ao mostrar e liberadas ao fechar.
/// </summary>
internal sealed class ThumbPreview : Window
{
    private const double ThumbW = 210, ThumbH = 124;
    private readonly List<(IntPtr thumb, IntPtr source, Border box)> _thumbs = new();
    private readonly Rect _anchor; // em DIPs da tela
    private IntPtr _hwnd;

    public ThumbPreview(Rect anchor, string name, IReadOnlyList<AppWindows.Win> windows, ImageSource? icon,
        Action<IntPtr> activate, Action<IntPtr> close)
    {
        _anchor = anchor;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brushes.Transparent;
        FontFamily = Theme.UiFont;
        FontSize = 12;
        Foreground = (Brush)FindResource("Ink");

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (windows.Count == 0)
        {
            row.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 4, 0) });
        }
        foreach (var w in windows)
        {
            var win = w;
            var title = new TextBlock { Text = string.IsNullOrWhiteSpace(w.Title) ? name : w.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var x = new Button
            {
                Style = (Style)FindResource("SmallButton"), Height = 22, MinWidth = 22, Padding = new Thickness(0), ToolTip = "Fechar janela",
                Content = LineIcon.Of("X", 13),
            };
            x.Click += (_, e) => { close(win.Handle); e.Handled = true; };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(x, Dock.Right);
            head.Children.Add(x);
            if (icon is not null)
            {
                var img = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) };
                DockPanel.SetDock(img, Dock.Left);
                head.Children.Add(img);
            }
            head.Children.Add(title);

            // o lugar da miniatura (o DWM desenha por cima); minimizada não tem imagem: mostra o ícone grande
            var box = new Border { Width = ThumbW, Height = ThumbH, CornerRadius = new CornerRadius(Theme.RadiusItem), Background = (Brush)FindResource("Scrim") };
            if (w.Minimized && icon is not null)
                box.Child = new Image { Source = icon, Width = 40, Height = 40, Opacity = 0.8 };

            var card = new Border
            {
                Width = ThumbW + 16, Padding = new Thickness(8), CornerRadius = new CornerRadius(Theme.RadiusItem), Margin = new Thickness(3, 0, 3, 0),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new StackPanel { Children = { head, box } },
            };
            card.MouseEnter += (_, _) => card.Background = (Brush)FindResource("Hover");
            card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
            card.MouseLeftButtonUp += (_, _) => activate(win.Handle);
            if (!w.Minimized) _thumbs.Add((IntPtr.Zero, w.Handle, box));
            row.Children.Add(card);
        }

        // a dica clara no alto: "Navegador · 2 janelas abertas"
        var tip = new Border
        {
            Background = (Brush)FindResource("TooltipBg"), CornerRadius = new CornerRadius(Theme.RadiusItem), Padding = new Thickness(8, 3, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 0, 3, 8),
            Child = new TextBlock
            {
                Text = windows.Count switch { 0 => name, 1 => $"{name} · 1 janela aberta", var n => $"{name} · {n} janelas abertas" },
                Foreground = (Brush)FindResource("TooltipText"), FontWeight = FontWeights.SemiBold, FontSize = Theme.TextSmall,
            },
        };
        var stack = new StackPanel();
        stack.Children.Add(tip);
        stack.Children.Add(row);
        Content = new GlassBorder
        {
            Elevated = true,
            Padding = new Thickness(6, 8, 6, 8), Child = stack,
        };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_hwnd);
            if (HwndSource.FromHwnd(_hwnd) is { } src) src.CompositionTarget.BackgroundColor = Colors.Transparent;
            var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(_hwnd, ref m);
            Native.EnableBlur(_hwnd);
            _ = new ShadowWindow(this, Theme.RadiusSurface, true);
        };
        SizeChanged += (_, _) => { Place(); Shape(); UpdateThumbs(); };
        Closed += (_, _) => Unregister();
    }

    /// <summary>Centralizada acima do ícone, sem sair da tela.</summary>
    private void Place()
    {
        double left = _anchor.Left + _anchor.Width / 2 - ActualWidth / 2;
        Left = Math.Clamp(left, 4, SystemParameters.PrimaryScreenWidth - ActualWidth - 4);
        Top = _anchor.Top - ActualHeight - 10;
    }

    private void Shape()
    {
        if (_hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        Native.RoundCorners(_hwnd, (int)Math.Round(ActualWidth * dpi.DpiScaleX), (int)Math.Round(ActualHeight * dpi.DpiScaleY), (int)Math.Round(Theme.RadiusSurface * dpi.DpiScaleX));
    }

    /// <summary>Registra (uma vez) e posiciona cada miniatura no seu lugar, mantendo a proporção da janela.</summary>
    private void UpdateThumbs()
    {
        if (_hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        for (int i = 0; i < _thumbs.Count; i++)
        {
            var (thumb, source, box) = _thumbs[i];
            if (thumb == IntPtr.Zero)
            {
                if (DwmRegisterThumbnail(_hwnd, source, out thumb) != 0) continue;
                _thumbs[i] = (thumb, source, box);
            }
            Point p;
            try { p = box.TransformToAncestor(this).Transform(new Point(0, 0)); } catch { continue; }
            double x = p.X * dpi.DpiScaleX, y = p.Y * dpi.DpiScaleY, w = box.ActualWidth * dpi.DpiScaleX, h = box.ActualHeight * dpi.DpiScaleY;

            // cabe a janela inteira no quadro, centralizada
            if (DwmQueryThumbnailSourceSize(thumb, out var size) == 0 && size.cx > 0 && size.cy > 0)
            {
                double scale = Math.Min(w / size.cx, h / size.cy);
                double tw = size.cx * scale, th = size.cy * scale;
                x += (w - tw) / 2; y += (h - th) / 2; w = tw; h = th;
            }
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = 0x1 /*RECTDESTINATION*/ | 0x4 /*OPACITY*/ | 0x8 /*VISIBLE*/ | 0x10 /*SOURCECLIENTAREAONLY*/,
                rcDestination = new RECT { Left = (int)x, Top = (int)y, Right = (int)(x + w), Bottom = (int)(y + h) },
                opacity = 255, fVisible = true, fSourceClientAreaOnly = false,
            };
            DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    private void Unregister()
    {
        foreach (var (thumb, _, _) in _thumbs) if (thumb != IntPtr.Zero) DwmUnregisterThumbnail(thumb);
        _thumbs.Clear();
    }

    [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct PSIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public RECT rcDestination, rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out PSIZE size);
}
