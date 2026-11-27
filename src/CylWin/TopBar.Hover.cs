using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// Popups por hover só abrem depois que o mouse fica parado em cima do ícone por um tempo
/// ("hoverDelayMs" no config.json, padrão 500). Durante a espera, um brilho suave acende em
/// volta do item. Saiu antes: cancela. Clique continua abrindo na hora.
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
            k = 1 - (1 - k) * (1 - k); // acende rápido no começo e assenta no fim
            var rect = new Rect(1, 3, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 6));

            // halo: 5 contornos, do mais forte (perto) ao mais fraco (longe)
            for (int i = 4; i >= 0; i--)
            {
                byte a = (byte)(k * (70 - i * 13));
                var pen = new Pen(new SolidColorBrush(Color.FromArgb(a, _c.R, _c.G, _c.B)), 2);
                var r = rect; r.Inflate(i * 1.6, i * 1.6);
                dc.DrawRoundedRectangle(null, pen, r, 9 + i, 9 + i);
            }
            // um véu bem leve por dentro
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(k * 28), _c.R, _c.G, _c.B)), null, rect, 9, 9);
        }
    }
}
