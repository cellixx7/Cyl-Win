using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// Popups por hover só abrem depois que o mouse fica parado em cima do ícone por um tempo
/// ("hoverDelayMs" no config.json, padrão 300). Durante a espera, a borda do item vai
/// clareando aos poucos. Saiu antes: cancela. Clique continua abrindo na hora.
/// </summary>
public partial class TopBar
{
    private void HoverOpen(FrameworkElement anchor, Action open)
    {
        DispatcherTimer? timer = null;
        HoverProgress? bar = null;
        DateTime started = default;

        void Cancel()
        {
            timer?.Stop();
            timer = null;
            if (bar is not null) { AdornerLayer.GetAdornerLayer(anchor)?.Remove(bar); bar = null; }
        }

        anchor.MouseEnter += (_, _) =>
        {
            Cancel();
            if (_hoverDelayMs <= 0) { open(); return; }
            started = DateTime.Now;
            var layer = AdornerLayer.GetAdornerLayer(anchor);
            if (layer is not null) { bar = new HoverProgress(anchor, (Brush)FindResource("Accent")); layer.Add(bar); }
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            timer.Tick += (_, _) =>
            {
                double p = (DateTime.Now - started).TotalMilliseconds / _hoverDelayMs;
                if (p >= 1) { Cancel(); open(); return; }
                bar?.Set(p);
            };
            timer.Start();
        };
        anchor.MouseLeave += (_, _) => Cancel();
        anchor.PreviewMouseDown += (_, _) => Cancel(); // clicou: o clique decide
    }

    /// <summary>
    /// Brilho suave em volta do item enquanto o modal "carrega": camadas arredondadas de ciano,
    /// cada vez mais fracas para fora, que vão acendendo com o tempo.
    /// </summary>
    private sealed class HoverProgress : Adorner
    {
        private readonly Color _c;
        private double _p;

        public HoverProgress(UIElement el, Brush brush) : base(el)
        {
            _c = brush is SolidColorBrush s ? s.Color : Color.FromRgb(0x22, 0xD3, 0xEE);
            IsHitTestVisible = false;
        }

        public void Set(double p) { _p = p; InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            double k = Math.Clamp(_p, 0, 1);
            // só a borda do item, clareando aos poucos (um ciano bem claro, quase branco)
            var light = Color.FromRgb(
                (byte)(_c.R + (255 - _c.R) * 0.6), (byte)(_c.G + (255 - _c.G) * 0.6), (byte)(_c.B + (255 - _c.B) * 0.6));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(k * 190), light.R, light.G, light.B)), 1);
            var rect = new Rect(1.5, 3.5, Math.Max(0, size.Width - 3), Math.Max(0, size.Height - 7));
            dc.DrawRoundedRectangle(null, pen, rect, 9, 9);
        }
    }
}
