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

        anchor.Tag = "hover-border"; // o estilo tira o fundo claro de hover desses itens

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
            if (k <= 0) return;
            // a borda se preenche: começa embaixo, no meio, e corre pelos dois lados até
            // se encontrar em cima, clareando enquanto anda (ciano bem claro, quase branco)
            var light = Color.FromRgb(
                (byte)(_c.R + (255 - _c.R) * 0.6), (byte)(_c.G + (255 - _c.G) * 0.6), (byte)(_c.B + (255 - _c.B) * 0.6));
            const double t = 1.5;
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(110 + k * 130), light.R, light.G, light.B)), t)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
            };
            var r = new Rect(1.5, 2.5, Math.Max(0, size.Width - 3), Math.Max(0, size.Height - 5));
            double rad = Math.Min(8, r.Height / 2);

            // meia volta (de baixo no meio até em cima no meio), desenhada para a direita e espelhada
            var half = new PathGeometry(new[]
            {
                new PathFigure(new Point(r.Left + r.Width / 2, r.Bottom), new PathSegment[]
                {
                    new LineSegment(new Point(r.Right - rad, r.Bottom), true),
                    new ArcSegment(new Point(r.Right, r.Bottom - rad), new Size(rad, rad), 0, false, SweepDirection.Counterclockwise, true),
                    new LineSegment(new Point(r.Right, r.Top + rad), true),
                    new ArcSegment(new Point(r.Right - rad, r.Top), new Size(rad, rad), 0, false, SweepDirection.Counterclockwise, true),
                    new LineSegment(new Point(r.Left + r.Width / 2, r.Top), true),
                }, false),
            });
            double length = (r.Width / 2 - rad) * 2 + (r.Height - 2 * rad) + Math.PI * rad;
            pen.DashStyle = new DashStyle(new[] { k * length / t, length / t + 10 }, 0);

            dc.DrawGeometry(null, pen, half);
            dc.PushTransform(new ScaleTransform(-1, 1, r.Left + r.Width / 2, 0));
            dc.DrawGeometry(null, pen, half);
            dc.Pop();
        }
    }
}
