using System.IO;
using System.Windows;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using WpfColor = System.Windows.Media.Color;

namespace CylCodeHub;

/// <summary>
/// Ícone na bandeja do Windows enquanto o Hub trabalha em segundo plano (janela escondida).
/// Clique duplo reabre a janela; o menu tem "Abrir" e "Sair". As cores do menu vêm dos tokens
/// do tema (Theme\Tokens.xaml), não há cor solta aqui.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Drawing.Icon? _image;
    private Action? _balloonClick;

    public TrayIcon(Action open, Action exit)
    {
        try
        {
            var res = Application.GetResourceStream(new Uri("pack://application:,,,/icone.ico"));
            if (res is not null) using (var s = res.Stream) _image = new Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
        }
        catch { }

        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false, Renderer = new Renderer(), Font = new Drawing.Font("Segoe UI", 9.5f) };
        menu.BackColor = Token("C.SurfaceModal", opaque: true);
        menu.ForeColor = Token("C.Text");
        var openItem = new Forms.ToolStripMenuItem("Abrir o Cyl Code Hub") { Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold) };
        openItem.Click += (_, _) => open();
        var exitItem = new Forms.ToolStripMenuItem("Sair (encerra os Claudes)");
        exitItem.Click += (_, _) => exit();
        menu.Items.Add(openItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);
        foreach (Forms.ToolStripItem i in menu.Items) i.ForeColor = menu.ForeColor;

        _icon = new Forms.NotifyIcon { Icon = _image ?? Drawing.SystemIcons.Application, Text = "Cyl Code Hub", ContextMenuStrip = menu, Visible = false };
        _icon.DoubleClick += (_, _) => open();
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        _icon.BalloonTipClicked += (_, _) => { var a = _balloonClick ?? open; _balloonClick = null; a(); };
        _icon.BalloonTipClosed += (_, _) => _balloonClick = null;
    }

    public bool Visible
    {
        get => _icon.Visible;
        set => _icon.Visible = value;
    }

    /// <summary>Texto ao passar o mouse (o Windows corta em 63 caracteres).</summary>
    public string Tip
    {
        set => _icon.Text = value.Length > 63 ? value[..63] : value;
    }

    public void Balloon(string title, string text, Action? click = null)
    {
        try
        {
            _balloonClick = click;
            _icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.None);
        }
        catch { }
    }

    public void Dispose()
    {
        try { _icon.Visible = false; _icon.ContextMenuStrip?.Dispose(); _icon.Dispose(); _image?.Dispose(); } catch { }
    }

    /// <summary>Cor do Tokens.xaml convertida para o Windows Forms (o menu da bandeja não aceita transparência).</summary>
    private static Drawing.Color Token(string key, bool opaque = false)
    {
        try
        {
            var c = (WpfColor)Application.Current.FindResource(key);
            if (!opaque) return Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
            // mistura com preto, como ficaria o vidro sobre um fundo escuro
            double a = c.A / 255.0;
            return Drawing.Color.FromArgb(255, (int)(c.R * a), (int)(c.G * a), (int)(c.B * a));
        }
        catch { return opaque ? Drawing.Color.Black : Drawing.Color.White; }
    }

    private static Drawing.Color Blend(Drawing.Color under, Drawing.Color over)
    {
        double a = over.A / 255.0;
        int mix(int u, int o) => (int)(u * (1 - a) + o * a);
        return Drawing.Color.FromArgb(255, mix(under.R, over.R), mix(under.G, over.G), mix(under.B, over.B));
    }

    /// <summary>Menu escuro no tema "Obsidiana roxa".</summary>
    private sealed class Renderer : Forms.ToolStripProfessionalRenderer
    {
        public Renderer() : base(new Colors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Token("C.Text");
            base.OnRenderItemText(e);
        }
    }

    private sealed class Colors : Forms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Back = Token("C.SurfaceModal", opaque: true);
        private static readonly Drawing.Color Hover = Blend(Back, Token("C.AccentTint"));
        private static readonly Drawing.Color Edge = Blend(Back, Token("C.LineStrong"));
        private static readonly Drawing.Color Sep = Blend(Back, Token("C.Line"));

        public override Drawing.Color ToolStripDropDownBackground => Back;
        public override Drawing.Color ImageMarginGradientBegin => Back;
        public override Drawing.Color ImageMarginGradientMiddle => Back;
        public override Drawing.Color ImageMarginGradientEnd => Back;
        public override Drawing.Color MenuBorder => Edge;
        public override Drawing.Color MenuItemBorder => Hover;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color SeparatorDark => Sep;
        public override Drawing.Color SeparatorLight => Sep;
    }
}
