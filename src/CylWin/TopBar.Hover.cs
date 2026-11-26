using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// Popups por hover só abrem depois que o mouse fica parado em cima do ícone por um tempo
/// ("hoverDelayMs" no config.json, padrão 2000). Durante a espera, um traço fino embaixo do
/// ícone vai enchendo. Saiu antes: cancela. Clique continua abrindo na hora.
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

    /// <summary>Traço de 2 px embaixo do ícone que cresce do centro para os lados.</summary>
    private sealed class HoverProgress : Adorner
    {
        private readonly Brush _brush;
        private double _p;

        public HoverProgress(UIElement el, Brush brush) : base(el)
        {
            _brush = brush;
            IsHitTestVisible = false;
        }

        public void Set(double p) { _p = p; InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            double full = Math.Max(0, size.Width - 16);
            double w = full * Math.Clamp(_p, 0, 1);
            dc.DrawRoundedRectangle(_brush, null, new Rect((size.Width - w) / 2, size.Height - 5, w, 2), 1, 1);
        }
    }
}
