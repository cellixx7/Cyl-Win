using System.Runtime.CompilerServices;

namespace CylWin;

/// <summary>
/// Entrada do Cyl Win. Normal: abre o app (WPF). Com "--vigia PID": vira o vigia da barra do
/// Windows — um processo sem janela e sem WPF que só espera o Cyl Win terminar (sem consultar
/// nada: o Windows acorda o vigia quando o processo some) e devolve a barra se ninguém devolveu.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == TaskbarHider.WatchArg && int.TryParse(args[1], out int pid))
            return TaskbarHider.RunWatch(pid);
        if (args.Length >= 1 && args[0] == "--autoteste") return SelfTest();
        // a limpeza com administrador (Tarefa Agendada ou runas): sem WPF, sem janela
        if (args.Length >= 2 && args[0] == Cleanup.ElevatedArg) return Cleanup.RunElevated(args[1]);
        // só mede o que a limpeza apagaria (não apaga nada)
        if (args.Length >= 2 && args[0] == Cleanup.SimulateArg) return Cleanup.Simulate(args[1]);
        RunApp();
        return 0;
    }

    /// <summary>
    /// "--autoteste": monta as telas sem mostrar nada (sem trava de instância única, sem esconder a
    /// barra do Windows) para pegar erro de XAML/estilo antes de trocar a versão que está rodando.
    /// Resultado em %TEMP%\cylwin-autoteste.txt; código 0 = ok.
    /// </summary>
    /// <summary>Confere que Font.Ui e Font.Mono carregam os arquivos embutidos (e não o fallback do Windows).</summary>
    private static string FontCheck()
    {
        var parts = new List<string>();
        var checks = new (System.Windows.Media.FontFamily Family, System.Windows.FontWeight[] Weights)[]
        {
            (Theme.UiFont, new[] { System.Windows.FontWeights.Normal, System.Windows.FontWeights.SemiBold, System.Windows.FontWeights.Bold }),
            (Theme.MonoFont, new[] { System.Windows.FontWeights.Normal, System.Windows.FontWeights.SemiBold }),
        };
        foreach (var (family, weights) in checks)
            foreach (var w in weights)
            {
                var tf = new System.Windows.Media.Typeface(family, System.Windows.FontStyles.Normal, w, System.Windows.FontStretches.Normal);
                if (!tf.TryGetGlyphTypeface(out var g) || !g.FontUri.OriginalString.Contains("Theme/Fonts/", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Fonte embutida não carregou: {family.Source} peso {w}");
                parts.Add($"{w}={System.IO.Path.GetFileName(g.FontUri.OriginalString)}");
            }
        return string.Join(" ", parts);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SelfTest()
    {
        string log = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cylwin-autoteste.txt");
        try
        {
            var app = new App();
            app.InitializeComponent();
            Theme.Load(app.Resources);
            var size = new System.Windows.Size(1200, 60);
            void Lay(System.Windows.FrameworkElement e) { e.Measure(size); e.Arrange(new System.Windows.Rect(e.DesiredSize)); }

            var bar = new TopBar();
            Lay((System.Windows.FrameworkElement)bar.Content);
            var dock = new TaskDock(bar);
            Lay((System.Windows.FrameworkElement)dock.Content);
            var settings = new SettingsWindow(bar); // a tela de configurações (montada, sem mostrar)
            var sc = (System.Windows.FrameworkElement)settings.Content;
            sc.Measure(new System.Windows.Size(460, double.PositiveInfinity));
            sc.Arrange(new System.Windows.Rect(sc.DesiredSize));
            sc.UpdateLayout();
            SavePng(sc, "cylwin-config-amostra.png");
            string accent = AccentCheck();
            var row = new StatRow("Processador", "teste");
            row.Update(42, "42%", StatRow.ForLoad(42));
            Lay(row);
            foreach (var key in app.Resources.MergedDictionaries.SelectMany(d => d.Keys.Cast<object>()).ToList()) _ = app.Resources[key];
            Lay(new IconButton("Bell"));
            HubSample();
            string cleanup = CleanupCheck(bar);
            string fonts = FontCheck();
            System.IO.File.WriteAllText(log, "ok " + DateTime.Now.ToString("s") + " " + bar.FitDebug() + "\r\nfontes: " + fonts + "\r\ndestaque: " + accent + "\r\nlimpeza: " + cleanup);
            return 0;
        }
        catch (Exception ex)
        {
            System.IO.File.WriteAllText(log, ex.ToString());
            return 1;
        }
    }

    /// <summary>
    /// Troca a cor de destaque e volta (sem gravar nada): o pincel vivo do Theme muda de cor sem ser
    /// trocado nem congelado, e o recurso do Application (DynamicResource) também fica com a cor nova.
    /// </summary>
    private static string AccentCheck()
    {
        var before = (System.Windows.Media.SolidColorBrush)Theme.Brush("Accent");
        var original = before.Color;
        var target = Theme.Color("Preset.Verde");
        var probe = new System.Windows.Controls.Border();
        probe.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Accent");
        var host = new System.Windows.Window { Content = probe }; // dentro de uma janela, como no app (não abre)
        Theme.SetAccent(target);
        var after = (System.Windows.Media.SolidColorBrush)Theme.Brush("Accent");
        if (!ReferenceEquals(before, after) || before.IsFrozen || after.Color != target)
            throw new InvalidOperationException("O pincel vivo da cor de destaque não mudou.");
        if (probe.Background is not System.Windows.Media.SolidColorBrush dyn || dyn.Color != target)
            throw new InvalidOperationException("O DynamicResource da cor de destaque não mudou.");
        Theme.SetAccent(original);
        if (after.Color != original) throw new InvalidOperationException("A cor de destaque não voltou.");
        host.Close();
        return "ao vivo ok (pincel vivo e DynamicResource)";
    }

    /// <summary>
    /// Limpeza, sem apagar nada: o pedido para o processo elevado só deixa passar itens da lista
    /// com administrador (nada de caminho, nome inventado ou item do usuário); as pastas perigosas
    /// são recusadas; e o painel é montado com números de exemplo (cylwin-limpeza-amostra.png).
    /// </summary>
    private static string CleanupCheck(TopBar bar)
    {
        string id = new string('a', 32);
        string evil = "{\"versao\":1,\"id\":\"" + id + "\",\"itens\":[\"temp-windows\",\"C:\\\\Users\",\"..\\\\..\",\"brave\",\"prefetch\",\"temp-windows\",42]}";
        var parsed = Cleanup.ParseRequest(evil) ?? throw new InvalidOperationException("Limpeza: o pedido de teste não foi lido.");
        if (string.Join(",", parsed.items.Select(i => i.Id)) != "temp-windows,prefetch")
            throw new InvalidOperationException("Limpeza: o pedido aceitou algo fora da lista: " + string.Join(",", parsed.items.Select(i => i.Id)));
        if (Cleanup.ParseRequest("{\"versao\":1,\"id\":\"../x\",\"itens\":[\"prefetch\"]}") is not null)
            throw new InvalidOperationException("Limpeza: aceitou um id de pedido inválido.");
        foreach (var bad in new[] { @"C:\", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) })
            if (Cleanup.SafeRoot(bad)) throw new InvalidOperationException("Limpeza: aceitaria limpar " + bad);
        if (Cleanup.RunElevated(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pedido.json")) != 2)
            throw new InvalidOperationException("Limpeza: o modo elevado aceitou um pedido fora do lugar fixo.");
        if (Cleanup.Items.Select(i => i.Id).Distinct().Count() != Cleanup.Items.Count) throw new InvalidOperationException("Limpeza: id repetido.");

        var host = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        host.Children.Add(new System.Windows.Controls.Border { Child = bar.CleanSample(false), VerticalAlignment = System.Windows.VerticalAlignment.Top });

        host.Children.Add(new System.Windows.Controls.Border { Child = bar.CleanSample(true), VerticalAlignment = System.Windows.VerticalAlignment.Top, Margin = new System.Windows.Thickness(Theme.Space4, 0, 0, 0) });
        host.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        host.Arrange(new System.Windows.Rect(host.DesiredSize));
        host.UpdateLayout();
        SavePng(host, "cylwin-limpeza-amostra.png");
        return $"{Cleanup.Items.Count} itens, pedido elevado só aceita a lista ok, pastas perigosas recusadas ok";
    }

    /// <summary>Monta o monitor do Claude Code com um projeto de exemplo e grava a imagem em %TEMP%\cylwin-hub-amostra.png.</summary>
    private static void HubSample()
    {
        var now = DateTime.Now;
        var todos = new List<(string, string)> { ("Ler o código", "completed"), ("Criar o status.json", "completed"), ("Montar o painel", "in_progress"), ("Testar", "pending") };
        var p = new HubProject("x", "Cyl-Win", @"D:\Projetos\Cyl-Win", new List<HubAgent>
        {
            new("orquestrador", true, "Working", "mcp__cylhub__aguardar", now.AddMinutes(-12), null, "opus", 84_200, 56_000, 200_000, new()),
            new("tela-login", false, "Working", "Edit TopBar.xaml", now.AddMinutes(-3), "Refazer a tela de login", "sonnet", 41_000, 30_000, 200_000, todos),
            new("testes", false, "NeedsYou", "pediu permissão", now.AddMinutes(-1), "Rodar os testes", "haiku", 9_800, 9_000, 200_000, new()),
            new("docs", false, "Done", "terminou a resposta", now.AddMinutes(-20), "Atualizar o README", "haiku", 5_100, 5_000, 200_000, new()),
        });
        // consumo do plano de exemplo (sem rede): 5 h em atenção, semana normal
        ClaudeUsage.UseSample(new UsageSnapshot(new UsageLimit(78, now.AddHours(2).AddMinutes(10)), new UsageLimit(32, now.AddDays(5).AddHours(17)), now.AddMinutes(-2)));
        HubStatus.UseSample(new List<HubProject> { p });

        var list = new System.Windows.Controls.StackPanel();
        list.Children.Add(UsageView.Card());
        list.Children.Add(HubView.Card(p, _ => { }));
        list.Children.Add(HubView.CompactRow(p, _ => { }));
        var popup = new GlassBorder { Elevated = true, Width = 380, Padding = new System.Windows.Thickness(Theme.Space4), Child = list };

        // o widget fixado, fechado e aberto, ao lado do painel da barra
        var widgets = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(Theme.Space4, 0, 0, 0) };
        var compact = new HubWidget(_ => { }, () => { }).TakePanel(false);
        compact.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        widgets.Children.Add(compact);
        var wide = new HubWidget(_ => { }, () => { }).TakePanel(true);
        wide.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        wide.Margin = new System.Windows.Thickness(0, Theme.Space4, 0, 0);
        widgets.Children.Add(wide);

        var panel = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        panel.Children.Add(new System.Windows.Controls.Border { Child = popup, VerticalAlignment = System.Windows.VerticalAlignment.Top });
        panel.Children.Add(widgets);
        System.Windows.Documents.TextElement.SetFontFamily(panel, Theme.UiFont);
        System.Windows.Documents.TextElement.SetFontSize(panel, Theme.TextBody);
        System.Windows.Documents.TextElement.SetForeground(panel, Theme.Brush("Text"));
        panel.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        panel.Arrange(new System.Windows.Rect(panel.DesiredSize));
        panel.UpdateLayout();
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth * 2), (int)Math.Ceiling(panel.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2A, 0x2A, 0x33)), null, new System.Windows.Rect(0, 0, panel.ActualWidth, panel.ActualHeight));
        bmp.Render(bg);
        bmp.Render(panel);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using (var fs = System.IO.File.Create(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cylwin-hub-amostra.png"))) enc.Save(fs);
    }

    /// <summary>Grava um elemento já arranjado como imagem em %TEMP% (fundo escuro por baixo, 2x).</summary>
    private static void SavePng(System.Windows.FrameworkElement e, string name)
    {
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth * 2), (int)Math.Ceiling(e.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(Theme.Brush("ShadowInk"), null, new System.Windows.Rect(0, 0, e.ActualWidth, e.ActualHeight));
        bmp.Render(bg);
        bmp.Render(e);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = System.IO.File.Create(System.IO.Path.Combine(System.IO.Path.GetTempPath(), name));
        enc.Save(fs);
    }

    // separado para o vigia não carregar nada do WPF
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunApp()
    {
        var app = new App();
        app.InitializeComponent();
        Theme.Load(app.Resources); // as cores do tema, antes de qualquer janela
        app.Run();
    }
}
