using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace CylCodeHub;

/// <summary>
/// Anexos nos terminais: Ctrl+V (ou Shift+Insert) com print vira um PNG em %APPDATA%\CylCodeHub\anexos
/// e o caminho é digitado no terminal; arquivos copiados no Explorer viram os caminhos entre aspas;
/// texto é colado como texto. Arrastar arquivos para o terminal faz o mesmo. Nada de Enter: o usuário
/// termina a mensagem.
///
/// Por que um filtro de mensagens: o terminal é uma janela nativa (HwndHost) e as teclas vão direto
/// para ela, sem passar pelo PreviewKeyDown do WPF. O ComponentDispatcher vê cada mensagem da fila da
/// thread antes de ela ser traduzida e entregue, então dá para pegar o Ctrl+V (e o WM_DROPFILES) ali e
/// marcar como tratado: o terminal nem chega a receber o ^V.
/// </summary>
internal static class Attachments
{
    public static string Dir => Path.Combine(Config.Dir, "anexos");
    private static Func<IEnumerable<TerminalTile>>? _tiles;
    /// <summary>Liga o filtro de teclas e de arquivos soltos para os terminais dos blocos.</summary>
    public static void Install(Func<IEnumerable<TerminalTile>> tiles)
    {
        if (_tiles is not null) return;
        _tiles = tiles;
        ComponentDispatcher.ThreadPreprocessMessage += OnThreadMessage;
        Task.Run(Cleanup);
    }

    private const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104, WM_DROPFILES = 0x0233;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_INSERT = 0x2D, VK_V = 0x56;

    private static void OnThreadMessage(ref MSG msg, ref bool handled)
    {
        if (handled || _tiles is null) return;
        if (msg.message == WM_KEYDOWN)
        {
            int vk = (int)msg.wParam;
            if (vk != VK_V && vk != VK_INSERT) return;
            bool ctrl = Down(VK_CONTROL), shift = Down(VK_SHIFT), alt = Down(VK_MENU);
            bool paste = vk == VK_V ? ctrl && !alt && !shift : shift && !ctrl && !alt;
            if (!paste) return;
            var tile = Owner(msg.hwnd);
            if (tile is null) return;
            handled = true;
            // repetição automática da tecla segurada não cola de novo
            if (((long)msg.lParam & (1L << 30)) != 0) return;
            tile.PasteFromClipboard();
        }
        else if (msg.message == WM_DROPFILES)
        {
            var tile = Owner(msg.hwnd);
            if (tile is null) return;
            handled = true;
            var files = DroppedFiles(msg.wParam);
            if (files.Count > 0) tile.InsertPaths(files);
        }
    }

    private static TerminalTile? Owner(IntPtr hwnd)
    {
        if (_tiles is null || hwnd == IntPtr.Zero) return null;
        foreach (var t in _tiles())
            if (t.OwnsWindow(hwnd)) return t;
        return null;
    }

    private static bool Down(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    // ---------------- clipboard ----------------

    /// <summary>O que colar a partir do clipboard: caminhos de arquivos, um print salvo em PNG ou o texto.</summary>
    public static (string text, string kind)? FromClipboard()
    {
        var data = TryGet(Clipboard.GetDataObject);
        if (data is null) return null;
        if (TryGet(() => data.GetDataPresent(DataFormats.FileDrop)) && TryGet(() => data.GetData(DataFormats.FileDrop)) is string[] files && files.Length > 0)
            return (Quote(files), "arquivos");
        if (SaveImage(data) is { } png)
            return (Quote(new[] { png }), "imagem");
        if (TryGet(() => data.GetDataPresent(DataFormats.UnicodeText)) && TryGet(() => data.GetData(DataFormats.UnicodeText)) is string text && text.Length > 0)
            return (text, "texto");
        return null;
    }

    /// <summary>Arquivos ou imagem de um arrastar e soltar do WPF (sobre o cabeçalho ou o cartão do bloco).</summary>
    public static string? FromDrop(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            return Quote(files);
        if (SaveImage(data) is { } png) return Quote(new[] { png });
        return null;
    }

    /// <summary>Caminhos entre aspas, separados por espaço, com um espaço no fim para continuar digitando.</summary>
    public static string Quote(IEnumerable<string> paths) => string.Join(" ", paths.Select(p => "\"" + p + "\"")) + " ";

    /// <summary>Salva a imagem do clipboard (ou do arrastar) como PNG na pasta de anexos e devolve o caminho.</summary>
    private static string? SaveImage(IDataObject data)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string file = Path.Combine(Dir, $"print-{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}.png");
            // o formato "PNG" (Ferramenta de Captura, navegadores) já vem pronto e com transparência certa
            if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream ms && ms.Length > 0)
            {
                File.WriteAllBytes(file, ms.ToArray());
                return file;
            }
            if (!data.GetDataPresent(DataFormats.Bitmap) && !data.GetDataPresent(DataFormats.Dib)) return null;
            var img = data.GetData(DataFormats.Bitmap) as BitmapSource ?? Clipboard.GetImage();
            if (img is null) return null;
            // o DIB do Print Screen vem com o canal alfa zerado: grava sem alfa para não sair transparente
            if (img.Format.BitsPerPixel == 32) img = new FormatConvertedBitmap(img, System.Windows.Media.PixelFormats.Bgr32, null, 0);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using (var fs = File.Create(file)) enc.Save(fs);
            return file;
        }
        catch (Exception ex)
        {
            App.LogError("anexo (imagem)", ex, brief: true);
            return null;
        }
    }

    /// <summary>Apaga anexos com mais de 7 dias.</summary>
    public static void Cleanup()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            var limit = DateTime.Now.AddDays(-7);
            foreach (var f in Directory.EnumerateFiles(Dir))
                try { if (File.GetLastWriteTime(f) < limit) File.Delete(f); } catch { }
        }
        catch { }
    }

    /// <summary>O clipboard às vezes está preso por outro programa: tenta de novo algumas vezes.</summary>
    private static T? TryGet<T>(Func<T> get)
    {
        for (int i = 0; i < 5; i++)
        {
            try { return get(); }
            catch (COMException) { Thread.Sleep(40); }
            catch (Exception) { return default; }
        }
        return default;
    }

    // ---------------- arquivos soltos (WM_DROPFILES) ----------------

    /// <summary>Faz a janela nativa do terminal aceitar arquivos arrastados do Explorer.</summary>
    public static void AcceptFiles(IntPtr hwnd) { if (hwnd != IntPtr.Zero) DragAcceptFiles(hwnd, true); }

    private static List<string> DroppedFiles(IntPtr hdrop)
    {
        var list = new List<string>();
        try
        {
            uint n = DragQueryFile(hdrop, 0xFFFFFFFF, null, 0);
            for (uint i = 0; i < n; i++)
            {
                uint len = DragQueryFile(hdrop, i, null, 0);
                var sb = new StringBuilder((int)len + 1);
                DragQueryFile(hdrop, i, sb, len + 1);
                list.Add(sb.ToString());
            }
        }
        finally { DragFinish(hdrop); }
        return list;
    }

    [DllImport("user32.dll")] private static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] public static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr hwnd, bool accept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr hdrop, uint index, StringBuilder? file, uint size);
    [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr hdrop);
}
