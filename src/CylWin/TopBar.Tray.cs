using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CylWin;

/// <summary>
/// Bandeja: a setinha abre uma gaveta com os ícones da área de notificação do Windows.
/// Arrastar um ícone da gaveta para a barra fixa ele ali; arrastar da barra para fora
/// (ou de volta para a gaveta) tira. Cliques vão para o app como na bandeja original.
/// </summary>
public partial class TopBar
{
    private const string TrayFormat = "CylWinTray";

    private HoverPopup? _tray;
    private WrapPanel? _trayGrid;
    private TextBlock? _trayHint;
    private List<TrayIcon> _trayIcons = new();
    private string _pinnedSignature = "";
    private bool _trayDragging;
    private Point _dragStart;

    private void SetupTray()
    {
        // a gaveta abre só no clique (sem hover)
        Bar.AllowDrop = true;
        Bar.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(TrayFormat) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        Bar.Drop += (_, e) =>
        {
            if (e.Data.GetData(TrayFormat) is not string data) return;
            var (from, key) = (data.Split('|', 2)[0], data.Split('|', 2)[1]);
            if (from != "drawer") return;
            var pinned = Config.TrayPinned;
            if (!pinned.Contains(key)) { pinned.Add(key); Config.TrayPinned = pinned; }
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            RefreshTray(force: true);
        };
        if (Config.TrayPinned.Count > 0) RefreshTray(force: true);
    }

    private void Tray_Click(object sender, RoutedEventArgs e)
    {
        if (_tray?.Popup.IsOpen == true) Close(_tray); // clicar de novo fecha
        else OpenTray();
    }

    private void OpenTray()
    {
        if (_tray is null)
        {
            var root = new StackPanel();
            root.Children.Add(new TextBlock { Text = "Bandeja", FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 8) });
            _trayGrid = new WrapPanel();
            root.Children.Add(_trayGrid);
            _trayHint = new TextBlock
            {
                Text = "Arraste um ícone para a barra para deixá-lo sempre à mão. Para tirar, arraste de volta.",
                FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Brush("InkSoft"), Margin = new Thickness(0, 10, 0, 0),
            };
            root.Children.Add(_trayHint);
            var panel = PopupPanel(240, root);
            panel.AllowDrop = true;
            panel.Drop += (_, e) =>
            {
                if (e.Data.GetData(TrayFormat) is string data && data.StartsWith("bar|")) Unpin(data[4..]);
                e.Handled = true;
            };
            _tray = MakePopup(TrayButton, panel, 400);
        }
        foreach (var hp in _popups) if (hp != _tray && hp.Popup.IsOpen) Close(hp);
        RefreshTray(force: true);
        Open(_tray);
    }

    /// <summary>Relê a bandeja. Na barra só redesenha se algo mudou (app abriu/fechou, ícone trocou).</summary>
    private void RefreshTray(bool force = false)
    {
        try { _trayIcons = TrayIcons.List(); } catch { _trayIcons = new(); }

        var pinned = Config.TrayPinned;
        var shown = pinned.Select(k => _trayIcons.FirstOrDefault(i => i.Key == k)).Where(i => i is not null).Cast<TrayIcon>().ToList();
        string signature = string.Join(";", shown.Select(i => $"{i.Key}:{i.HIcon}:{i.Tip}"));
        if (force || signature != _pinnedSignature)
        {
            _pinnedSignature = signature;
            TrayPinnedPanel.Children.Clear();
            foreach (var icon in shown) TrayPinnedPanel.Children.Add(TrayButtonFor(icon, inBar: true));
        }

        if (_trayGrid is not null && (_tray?.Popup.IsOpen == true || force))
        {
            _trayGrid.Children.Clear();
            // barra estreita: os fixados que não couberam voltam para a gaveta
            bool pinnedHidden = TrayPinnedPanel.Visibility != Visibility.Visible;
            foreach (var icon in _trayIcons.Where(i => pinnedHidden || !pinned.Contains(i.Key)))
                _trayGrid.Children.Add(TrayButtonFor(icon, inBar: false));
            if (_trayGrid.Children.Count == 0)
                _trayGrid.Children.Add(new TextBlock
                {
                    Text = _trayIcons.Count == 0 ? "Não consegui ler a bandeja do Windows." : "Todos os ícones já estão na barra.",
                    FontSize = 12, Foreground = Brush("InkSoft"),
                });
        }
    }

    private Button TrayButtonFor(TrayIcon icon, bool inBar)
    {
        var img = new Image { Width = 16, Height = 16, Source = TrayIcons.Image(icon), SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var b = new Button
        {
            Style = (Style)FindResource(inBar ? "BarButton" : "SmallButton"),
            Content = img,
            ToolTip = icon.Tip.Length > 0 ? icon.Tip : icon.ExeName,
            Width = inBar ? 30 : 36, Height = inBar ? double.NaN : 32,
            Padding = new Thickness(0),
        };
        if (img.Source is null)
            b.Content = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 12, Text = "" };

        b.Click += (_, _) => TrayIcons.Click(Current(icon), right: false);
        b.MouseDoubleClick += (_, _) => TrayIcons.Click(Current(icon), right: false, doubleClick: true);
        b.MouseRightButtonUp += (_, e) => { TrayIcons.Click(Current(icon), right: true); e.Handled = true; };

        b.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(this);
        b.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _trayDragging) return;
            var d = e.GetPosition(this) - _dragStart;
            if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
            _trayDragging = true;
            try
            {
                var result = DragDrop.DoDragDrop(b, new DataObject(TrayFormat, (inBar ? "bar|" : "drawer|") + icon.Key), DragDropEffects.Move);
                if (inBar && result == DragDropEffects.None) Unpin(icon.Key); // soltou fora da barra: tira
            }
            finally { _trayDragging = false; }
            e.Handled = true;
        };
        return b;
    }

    /// <summary>O ícone mais recente do mesmo app (o app pode ter recriado o ícone desde a última leitura).</summary>
    private TrayIcon Current(TrayIcon icon)
    {
        try { return TrayIcons.List().FirstOrDefault(i => i.Key == icon.Key) ?? icon; }
        catch { return icon; }
    }

    private void Unpin(string key)
    {
        var pinned = Config.TrayPinned;
        if (pinned.Remove(key)) Config.TrayPinned = pinned;
        RefreshTray(force: true);
    }
}
