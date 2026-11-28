using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CylWin;

/// <summary>
/// Modais por hover só abrem depois que o mouse fica parado em cima do item por um tempo
/// ("hoverDelayMs" no config.json, padrão 300). Durante a espera, a borda do item acende num
/// fade suave; saiu antes, ela apaga e nada abre. Clique continua abrindo na hora.
/// </summary>
public partial class TopBar
{
    internal void HoverOpen(FrameworkElement anchor, Action open)
    {
        DispatcherTimer? timer = null;
        HoverBorder? border = null;

        void StopTimer() { timer?.Stop(); timer = null; }

        void FadeOutBorder()
        {
            if (border is null) return;
            var b = border;
            border = null;
            var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
            a.Completed += (_, _) => AdornerLayer.GetAdornerLayer(anchor)?.Remove(b);
            b.BeginAnimation(OpacityProperty, a);
        }

        anchor.Tag = "hover-border"; // o estilo tira o fundo claro de hover desses itens

        anchor.MouseEnter += (_, _) =>
        {
            StopTimer();
            if (_hoverDelayMs <= 0) { open(); return; }

            var layer = AdornerLayer.GetAdornerLayer(anchor);
            if (layer is not null)
            {
                if (border is not null) layer.Remove(border);
                border = new HoverBorder(anchor, (Brush)FindResource("Accent")) { Opacity = 0 };
                layer.Add(border);
                border.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(_hoverDelayMs)));
            }
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_hoverDelayMs) };
            timer.Tick += (_, _) => { StopTimer(); open(); }; // a borda fica acesa enquanto o mouse estiver no item
            timer.Start();
        };
        anchor.MouseLeave += (_, _) => { StopTimer(); FadeOutBorder(); };
        anchor.PreviewMouseDown += (_, _) => StopTimer(); // clicou: o clique decide
    }

    /// <summary>A borda arredondada do item, num ciano bem claro. Quem anima é a opacidade.</summary>
    private sealed class HoverBorder : Adorner
    {
        private readonly Pen _pen;

        public HoverBorder(UIElement el, Brush accent) : base(el)
        {
            var c = accent is SolidColorBrush s ? s.Color : Color.FromRgb(0x22, 0xD3, 0xEE);
            var light = Color.FromArgb(230,
                (byte)(c.R + (255 - c.R) * 0.6), (byte)(c.G + (255 - c.G) * 0.6), (byte)(c.B + (255 - c.B) * 0.6));
            _pen = new Pen(new SolidColorBrush(light), 1.2);
            _pen.Freeze();
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            var r = new Rect(1, 2, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 4));
            dc.DrawRoundedRectangle(null, _pen, r, 8, 8);
        }
    }
}
