using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CylWin;

/// <summary>
/// Acesso aos tokens do design system (Theme\Tokens.xaml, direÃ§Ã£o "Obsidiana roxa").
/// As cores moram SÃ“ no Tokens.xaml; aqui ficam os nÃºmeros (raios, tamanhos, espaÃ§os,
/// sombras, tempos) e a troca do roxo pelo "accent" do config.json (#RRGGBB).
///   "glassMode": "acrylic" liga o acrÃ­lico do Windows por baixo (padrÃ£o: desfoque simples).
/// </summary>
internal static class Theme
{
    // ---- raios: sÃ³ trÃªs ----
    public const double RadiusBadge = 5, RadiusItem = 7, RadiusSurface = 12;
    // ---- espaÃ§os ----
    public const double Space1 = 4, Space2 = 8, Space3 = 12, Space4 = 16, Space6 = 24;
    // ---- texto: 11 / 12 / 13 / 14 / 16 / 22 ----
    public const double TextCaption = 11, TextSmall = 12, TextBody = 13, TextStrong = 14, TextTitle = 16, TextDisplay = 22;
    // ---- movimento ----
    public static readonly Duration Fast = new(TimeSpan.FromMilliseconds(120));
    public static readonly Duration Base = new(TimeSpan.FromMilliseconds(180));
    public static readonly Duration Slow = new(TimeSpan.FromMilliseconds(300));
    public static readonly IEasingFunction EaseOut = Freeze(new QuinticEase { EasingMode = EasingMode.EaseOut });
    public const double PressScale = 0.96, OpenShift = 6;

    // ---- sombras (CSS â†’ WPF): superfÃ­cies 0 8px 24px .55, modais 0 24px 60px .65 ----
    public const double ShadowBlur = 24, ShadowY = 8, ShadowOpacity = 0.55;
    public const double ModalShadowBlur = 44, ModalShadowY = 20, ModalShadowOpacity = 0.65;
    /// <summary>Margem em volta de um popup/modal reservada para a sombra (o popup compensa no deslocamento).</summary>
    public const double ShadowPad = 48;
    /// <summary>Margem dos menus (sombra de superfÃ­cie).</summary>
    public const double MenuPad = 28;

    public static bool Acrylic { get; private set; }

    /// <summary>Chamar uma vez, antes de abrir janelas: aplica o "accent" do config.json, se houver.</summary>
    public static void Load(ResourceDictionary res)
    {
        Acrylic = Config.Str("glassMode") == "acrylic";
        // tudo o que entra nos dicionários do Application fica congelado (o WPF sela os valores),
        // então os pincéis de destaque que o código usa moram aqui fora, vivos (ver SetAccent)
        foreach (var key in AccentKeys)
            if (res[key] is SolidColorBrush b) Live[key] = new SolidColorBrush(b.Color);
        if (Config.Str("accent") is { } hex && TryColor(hex, out var a)) ApplyAccent(res, a);
    }

    private static readonly string[] AccentKeys = { "Accent", "AccentSoft", "AccentTint", "AccentFill", "AccentLine" };

    /// <summary>Os pincéis de destaque não congelados que Theme.Brush entrega (só na thread da interface).</summary>
    private static readonly Dictionary<string, SolidColorBrush> Live = new();

    /// <summary>A cor de destaque mudou (tela de configurações): quem guarda cor calculada refaz.</summary>
    public static event Action? AccentChanged;

    /// <summary>
    /// Troca a cor de destaque na hora, em todas as janelas (null = volta ao roxo do Tokens.xaml).
    /// Dois caminhos: os pincéis vivos de Theme.Brush mudam de cor (o código que já os usa vê na
    /// hora), e o recurso do Application é trocado por um novo (os DynamicResource dos XAML pegam).
    /// </summary>
    public static void SetAccent(Color? accent)
    {
        var res = Application.Current.Resources;
        if (accent is { } a) ApplyAccent(res, a);
        else
        {
            Set(res, "Accent", Color("Accent"));
            Set(res, "AccentSoft", Color("AccentSoft"));
            Set(res, "AccentTint", Color("AccentTint"));
            Set(res, "AccentFill", Color("AccentTint"));
            Set(res, "AccentLine", Color("AccentLine"));
        }
        AccentChanged?.Invoke();
    }

    private static void ApplyAccent(ResourceDictionary res, Color a)
    {
        a.A = 255;
        Set(res, "Accent", a);
        Set(res, "AccentSoft", Mix(a, Color("Text"), 0.4));
        Set(res, "AccentTint", WithA(a, 0x21 / 255.0));
        Set(res, "AccentFill", WithA(a, 0x21 / 255.0));
        Set(res, "AccentLine", WithA(a, 0x73 / 255.0));
    }

    /// <summary>"#RRGGBB" de uma cor (para gravar no config.json).</summary>
    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Brush Brush(string key) => Live.TryGetValue(key, out var live) ? live : (Brush)Application.Current.Resources[key];
    public static Color Color(string key) => (Color)Application.Current.Resources["C." + key];
    /// <summary>Um token de cor como "#RRGGBB" (para páginas HTML).</summary>
    public static string Css(string key) { var c = Color(key); return $"#{c.R:X2}{c.G:X2}{c.B:X2}"; }
    public static Color Accent => Brush("Accent") is SolidColorBrush b ? b.Color : Color("Accent");
    public static FontFamily UiFont => (FontFamily)Application.Current.Resources["Font.Ui"];
    public static FontFamily MonoFont => (FontFamily)Application.Current.Resources["Font.Mono"];

    private static void Set(ResourceDictionary res, string key, Color c)
    {
        res[key] = new SolidColorBrush(c);
        if (Live.TryGetValue(key, out var live)) live.Color = c;
    }

    // ---------------- ajudantes de cor ----------------

    public static bool TryColor(string hex, out Color c)
    {
        try { c = (Color)ColorConverter.ConvertFromString(hex.Trim()); return true; }
        catch { c = default; return false; }
    }

    public static Color WithA(Color c, double a) => System.Windows.Media.Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);

    public static Color Mix(Color a, Color b, double t) => System.Windows.Media.Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}
