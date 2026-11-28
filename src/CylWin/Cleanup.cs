using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CylWin;

/// <summary>Uma pasta (ou só alguns arquivos dela) cujo CONTEÚDO pode sair. A pasta em si fica.</summary>
/// <param name="Pattern">só os arquivos do primeiro nível com este nome (ex.: "thumbcache_*.db"); null = tudo, com subpastas</param>
/// <param name="MinAge">só o que não muda há esse tempo (pastas temporárias: um instalador pode estar usando)</param>
internal sealed record CleanTarget(string Root, string? Pattern = null, TimeSpan? MinAge = null);

/// <summary>Um item da lista da limpeza. A lista é fixa (<see cref="Cleanup.Items"/>): nada de caminho vindo de fora.</summary>
internal sealed class CleanItem
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    /// <summary>Pasta do sistema: só o processo com administrador limpa.</summary>
    public bool Admin { get; init; }
    public bool DefaultOn { get; init; } = true;
    /// <summary>Lixeira do Windows (vai pela API, não por pasta).</summary>
    public bool RecycleBin { get; init; }
    /// <summary>Nome do app para "pulado: Brave está aberto" e os processos que contam como aberto.</summary>
    public string? AppName { get; init; }
    public string[] Processes { get; init; } = Array.Empty<string>();
    public Func<IEnumerable<CleanTarget>> Targets { get; init; } = () => Array.Empty<CleanTarget>();
}

/// <summary>Quanto um item ocupa (ou quanto liberou) e o que ficou para trás.</summary>
internal sealed record CleanResult(string Id, long Bytes, int Files, int Skipped, string? Note);

/// <summary>
/// A limpeza de arquivos temporários e caches. Só apaga o CONTEÚDO de uma lista fixa de pastas
/// (nunca a pasta, nunca dados do usuário), não segue atalhos de pasta (junções e links
/// simbólicos: apaga o link, não o que ele aponta) e pula em silêncio o arquivo em uso.
///
/// As pastas do sistema precisam de administrador: o app grava um pedido (só os nomes dos
/// itens) em %LOCALAPPDATA%\CylWin\limpeza e roda "CylWin.exe --limpeza pedido.json" elevado
/// — pela Tarefa Agendada "Cyl Win Limpeza" (sem UAC, ver scripts\instalar-limpeza.ps1) ou, sem
/// ela, pedindo permissão uma vez. O processo elevado só aceita os nomes desta lista.
/// </summary>
internal static class Cleanup
{
    public const string TaskName = "Cyl Win Limpeza";
    public const string ElevatedArg = "--limpeza";
    public const string SimulateArg = "--limpeza-simular";
    private const int Protocol = 1;

    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static readonly TimeSpan OneDay = TimeSpan.FromDays(1);

    /// <summary>Onde o app e o processo elevado conversam (pedido, progresso, resultado).</summary>
    public static string Folder { get; } = Path.Combine(Local, "CylWin", "limpeza");
    public static string RequestPath { get; } = Path.Combine(Folder, "pedido.json");
    public static string ProgressPath { get; } = Path.Combine(Folder, "progresso.json");
    public static string ResultPath { get; } = Path.Combine(Folder, "resultado.json");

    public static readonly IReadOnlyList<CleanItem> Items = new List<CleanItem>
    {
        new()
        {
            Id = "temp-usuario", Title = "Arquivos temporários",
            Description = "Sobras de instalações e programas. O que mudou nas últimas 24 horas fica.",
            Targets = () => new[] { new CleanTarget(Path.GetTempPath(), MinAge: OneDay) },
        },
        new()
        {
            Id = "temp-windows", Title = "Temporários do Windows", Admin = true,
            Description = "A pasta Temp do próprio Windows. O que mudou nas últimas 24 horas fica.",
            Targets = () => new[] { new CleanTarget(Path.Combine(Windows, "Temp"), MinAge: OneDay) },
        },
        new()
        {
            Id = "windows-update", Title = "Downloads do Windows Update", Admin = true,
            Description = "Atualizações já baixadas. Se faltar alguma, o Windows baixa de novo.",
            Targets = () => new[] { new CleanTarget(Path.Combine(Windows, "SoftwareDistribution", "Download")) },
        },
        new()
        {
            Id = "prefetch", Title = "Pré-carregamento (Prefetch)", Admin = true, DefaultOn = false,
            Description = "O Windows refaz sozinho. Os programas podem abrir um pouco mais devagar na primeira vez.",
            Targets = () => new[] { new CleanTarget(Path.Combine(Windows, "Prefetch"), "*.pf") },
        },
        new()
        {
            Id = "miniaturas", Title = "Miniaturas de imagens",
            Description = "As prévias das fotos nas pastas. O Windows refaz quando você abrir a pasta.",
            Targets = () => new[] { new CleanTarget(Path.Combine(Local, "Microsoft", "Windows", "Explorer"), "thumbcache_*.db") },
        },
        new()
        {
            Id = "relatorios-erro", Title = "Relatórios de erro",
            Description = "Registros que o Windows guarda quando um programa trava.",
            Targets = () => new[] { new CleanTarget(Path.Combine(Local, "Microsoft", "Windows", "WER")) },
        },
        new()
        {
            Id = "relatorios-erro-sistema", Title = "Relatórios de erro do sistema", Admin = true,
            Description = "Os mesmos registros, da parte do Windows que vale para todos os usuários.",
            Targets = () => new[] { "ReportArchive", "ReportQueue", "Temp" }
                .Select(s => new CleanTarget(Path.Combine(ProgramData, "Microsoft", "Windows", "WER", s))),
        },
        new()
        {
            Id = "despejos", Title = "Despejos de travamento",
            Description = "Cópias da memória de programas que fecharam com erro.",
            Targets = () => new[] { new CleanTarget(Path.Combine(Local, "CrashDumps")) },
        },
        new()
        {
            Id = "inetcache", Title = "Cache da internet do Windows",
            Description = "Páginas e imagens guardadas por partes antigas do Windows.",
            Targets = () => new[] { new CleanTarget(Path.Combine(Local, "Microsoft", "Windows", "INetCache")) },
        },
        new()
        {
            Id = "shaders", Title = "Cache de gráficos (shaders)",
            Description = "A placa de vídeo refaz. Jogos podem engasgar um pouco na primeira partida.",
            Targets = () => new[]
            {
                Path.Combine(Local, "D3DSCache"),
                Path.Combine(Local, "NVIDIA", "DXCache"), Path.Combine(Local, "NVIDIA", "GLCache"),
                Path.Combine(Local, "AMD", "DxCache"), Path.Combine(Local, "AMD", "DxcCache"), Path.Combine(Local, "AMD", "GLCache"),
            }.Select(p => new CleanTarget(p)),
        },
        new()
        {
            Id = "brave", Title = "Cache do Brave", AppName = "Brave", Processes = new[] { "brave" },
            Description = "Só o cache das páginas. Senhas, histórico, cookies e logins ficam.",
            Targets = () => BraveTargets(),
        },
        new()
        {
            Id = "discord", Title = "Cache do Discord", AppName = "Discord", Processes = new[] { "Discord" },
            Description = "Imagens e arquivos guardados. Sua conta e mensagens ficam.",
            Targets = () => new[] { "Cache", "Code Cache", "GPUCache" }.Select(s => new CleanTarget(Path.Combine(Roaming, "discord", s))),
        },
        new()
        {
            Id = "spotify", Title = "Cache do Spotify", AppName = "Spotify", Processes = new[] { "Spotify" }, DefaultOn = false,
            Description = "Músicas guardadas para tocar mais rápido. As baixadas para ouvir sem internet também saem.",
            Targets = () => SpotifyTargets(),
        },
        new()
        {
            Id = "riot", Title = "Registros do VALORANT", AppName = "o VALORANT",
            Processes = new[] { "VALORANT", "VALORANT-Win64-Shipping", "RiotClientServices", "RiotClientUx", "RiotClientUxRender" },
            Description = "Só registros e o cache das páginas do jogo e do Riot Client.",
            Targets = () => RiotTargets(),
        },
        new()
        {
            Id = "steam", Title = "Cache da loja da Steam", AppName = "a Steam", Processes = new[] { "steam", "steamwebhelper" },
            Description = "As páginas da loja guardadas. Jogos e saves ficam.",
            Targets = () => new[] { new CleanTarget(Path.Combine(Local, "Steam", "htmlcache")) },
        },
        new()
        {
            Id = "lixeira", Title = "Lixeira", RecycleBin = true, DefaultOn = false,
            Description = "Esvazia a Lixeira. O que está nela some de vez.",
        },
    };

    public static CleanItem? Find(string id) => Items.FirstOrDefault(i => i.Id == id);

    private static IEnumerable<CleanTarget> BraveTargets()
    {
        string data = Path.Combine(Local, "BraveSoftware", "Brave-Browser", "User Data");
        if (!Directory.Exists(data)) yield break;
        string[] caches = { "Cache", "Code Cache", "GPUCache", Path.Combine("Service Worker", "CacheStorage") };
        IEnumerable<string> profiles;
        try { profiles = Directory.EnumerateDirectories(data).ToList(); } catch { yield break; }
        foreach (var profile in profiles)
        {
            // um perfil tem "Preferences"; as outras pastas de User Data não são perfis
            if (!File.Exists(Path.Combine(profile, "Preferences"))) continue;
            foreach (var c in caches) yield return new CleanTarget(Path.Combine(profile, c));
        }
    }

    private static IEnumerable<CleanTarget> SpotifyTargets()
    {
        yield return new CleanTarget(Path.Combine(Local, "Spotify", "Data"));
        yield return new CleanTarget(Path.Combine(Local, "Spotify", "Storage"));
        // a versão da Microsoft Store guarda em outro lugar
        string packages = Path.Combine(Local, "Packages");
        List<string> store;
        try { store = Directory.Exists(packages) ? Directory.EnumerateDirectories(packages, "SpotifyAB.SpotifyMusic_*").ToList() : new(); }
        catch { store = new(); }
        foreach (var p in store)
        {
            yield return new CleanTarget(Path.Combine(p, "LocalCache", "Spotify", "Data"));
            yield return new CleanTarget(Path.Combine(p, "LocalCache", "Spotify", "Storage"));
        }
    }

    private static IEnumerable<CleanTarget> RiotTargets()
    {
        string saved = Path.Combine(Local, "VALORANT", "Saved");
        yield return new CleanTarget(Path.Combine(saved, "Logs"));
        List<string> web;
        try { web = Directory.Exists(saved) ? Directory.EnumerateDirectories(saved, "webcache*").ToList() : new(); }
        catch { web = new(); }
        foreach (var w in web) yield return new CleanTarget(w);
        yield return new CleanTarget(Path.Combine(Local, "Riot Games", "Riot Client", "Logs"));
    }

    // ---------------- medir e apagar ----------------

    /// <summary>O app que precisa estar fechado e está aberto (null = pode limpar).</summary>
    public static string? BlockingApp(CleanItem item)
    {
        foreach (var name in item.Processes)
        {
            var ps = Process.GetProcessesByName(name);
            bool open = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            if (open) return item.AppName ?? name;
        }
        return null;
    }

    /// <summary>Quanto o item ocupa agora (só lê).</summary>
    public static CleanResult Measure(CleanItem item)
    {
        if (item.RecycleBin)
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBin(null, ref info) == 0
                ? new CleanResult(item.Id, info.i64Size, (int)Math.Min(info.i64NumItems, int.MaxValue), 0, null)
                : new CleanResult(item.Id, 0, 0, 0, "não deu para ler a Lixeira");
        }
        var acc = new Acc();
        foreach (var t in item.Targets()) Walk(t, false, acc, null, CancellationToken.None);
        return new CleanResult(item.Id, acc.Bytes, acc.Files, 0, acc.Denied && acc.Files == 0 ? "só dá para medir com administrador" : null);
    }

    /// <summary>
    /// Limpa o item. progress recebe o total liberado até agora. Não confere se o app está aberto
    /// (quem chama confere, para dar o aviso certo).
    /// </summary>
    public static CleanResult Clean(CleanItem item, Action<long>? progress, CancellationToken ct)
    {
        if (item.RecycleBin)
        {
            var before = Measure(item);
            if (before.Files == 0) return new CleanResult(item.Id, 0, 0, 0, null);
            int hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
            return hr == 0
                ? new CleanResult(item.Id, before.Bytes, before.Files, 0, null)
                : new CleanResult(item.Id, 0, 0, 0, "não deu para esvaziar a Lixeira");
        }
        var acc = new Acc();
        foreach (var t in item.Targets())
        {
            if (ct.IsCancellationRequested) break;
            Walk(t, true, acc, progress, ct);
        }
        return new CleanResult(item.Id, acc.Bytes, acc.Files, acc.Skipped, acc.Denied && acc.Files == 0 ? "sem permissão para essa pasta" : null);
    }

    private sealed class Acc
    {
        public long Bytes;
        public int Files, Skipped;
        public bool Denied;
        public DateTime LastReport = DateTime.MinValue;
    }

    /// <summary>
    /// A pasta pode ser limpa? Tem de existir, ser uma pasta de verdade (não um atalho de pasta
    /// para outro lugar), não ser a raiz de um disco nem uma das pastas grandes do usuário.
    /// </summary>
    internal static bool SafeRoot(string root)
    {
        try
        {
            string full = Path.GetFullPath(root).TrimEnd('\\');
            if (!Directory.Exists(full)) return false;
            if (Path.GetPathRoot(full)?.TrimEnd('\\').Equals(full, StringComparison.OrdinalIgnoreCase) == true) return false;
            if (full.Count(c => c == '\\') < 2) return false; // C:\Algo é curto demais para ser cache
            var never = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Windows, ProgramData, Local, Roaming,
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
            };
            if (never.Any(n => n.Length > 0 && n.TrimEnd('\\').Equals(full, StringComparison.OrdinalIgnoreCase))) return false;
            // nenhum pedaço do caminho pode ser junção ou link (senão "a pasta" é outro lugar)
            for (var d = new DirectoryInfo(full); d is not null && d.Parent is not null; d = d.Parent)
                if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            return true;
        }
        catch { return false; }
    }

    private static readonly EnumerationOptions Plain = new() { IgnoreInaccessible = false, RecurseSubdirectories = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };

    private static void Walk(CleanTarget t, bool delete, Acc acc, Action<long>? progress, CancellationToken ct)
    {
        if (!SafeRoot(t.Root)) return;
        var cutoff = t.MinAge is { } age ? DateTime.UtcNow - age : (DateTime?)null;
        var root = new DirectoryInfo(t.Root);
        if (t.Pattern is not null)
        {
            List<FileInfo> files;
            try { files = root.EnumerateFiles(t.Pattern, Plain).ToList(); }
            catch { acc.Denied = true; return; }
            foreach (var f in files) File1(f, cutoff, delete, acc, progress);
            return;
        }
        WalkDir(root, true, cutoff, delete, acc, progress, ct);
    }

    private static void WalkDir(DirectoryInfo dir, bool isRoot, DateTime? cutoff, bool delete, Acc acc, Action<long>? progress, CancellationToken ct)
    {
        List<FileSystemInfo> entries;
        try { entries = dir.EnumerateFileSystemInfos("*", Plain).ToList(); }
        catch { if (isRoot) acc.Denied = true; return; }
        foreach (var e in entries)
        {
            if (ct.IsCancellationRequested) return;
            if (e is DirectoryInfo sub)
            {
                if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    // junção ou link simbólico: some só o link; o que ele aponta não é tocado
                    if (delete) { try { sub.Delete(false); } catch { } }
                    continue;
                }
                WalkDir(sub, false, cutoff, delete, acc, progress, ct);
                if (delete) { try { sub.Delete(false); } catch { /* ficou algo em uso dentro: a pasta fica */ } }
            }
            else if (e is FileInfo f) File1(f, cutoff, delete, acc, progress);
        }
    }

    private static void File1(FileInfo f, DateTime? cutoff, bool delete, Acc acc, Action<long>? progress)
    {
        long size;
        try
        {
            if (cutoff is { } c && f.LastWriteTimeUtc > c) return; // recente: fica, e nem conta
            size = f.Attributes.HasFlag(FileAttributes.ReparsePoint) ? 0 : f.Length;
        }
        catch { return; }
        if (!delete) { acc.Bytes += size; acc.Files++; return; }
        try
        {
            if (f.IsReadOnly) f.IsReadOnly = false;
            f.Delete();
            acc.Bytes += size;
            acc.Files++;
        }
        catch { acc.Skipped++; return; } // em uso ou sem permissão: pula em silêncio
        if (progress is not null && (DateTime.UtcNow - acc.LastReport).TotalMilliseconds > 150)
        {
            acc.LastReport = DateTime.UtcNow;
            progress(acc.Bytes);
        }
    }

    // ---------------- conversa com o processo elevado ----------------

    /// <summary>Grava o pedido para o processo elevado (só nomes de itens com administrador). Devolve o id do pedido.</summary>
    public static string WriteRequest(IEnumerable<string> ids)
    {
        Directory.CreateDirectory(Folder);
        string id = Guid.NewGuid().ToString("N");
        foreach (var p in new[] { ProgressPath, ResultPath }) { try { File.Delete(p); } catch { } }
        var o = new JsonObject
        {
            ["versao"] = Protocol, ["id"] = id,
            ["itens"] = new JsonArray(ids.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray()),
        };
        WriteAtomic(RequestPath, o);
        return id;
    }

    /// <summary>
    /// Lê um pedido e devolve SÓ os itens com administrador da lista fixa (nome desconhecido,
    /// caminho, item sem administrador: tudo é ignorado). Internal para o autoteste.
    /// </summary>
    internal static (string id, List<CleanItem> items)? ParseRequest(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            if (o["versao"]?.GetValue<int>() != Protocol) return null;
            string id = o["id"]?.GetValue<string>() ?? "";
            if (id.Length != 32 || !id.All(Uri.IsHexDigit)) return null;
            var items = (o["itens"] as JsonArray ?? new JsonArray())
                .Select(x => x is JsonValue v && v.TryGetValue(out string? s) ? s : null)
                .Select(s => s is null ? null : Find(s))
                .Where(i => i is { Admin: true })
                .Distinct()
                .Select(i => i!)
                .ToList();
            return (id, items);
        }
        catch { return null; }
    }

    /// <summary>
    /// "CylWin.exe --limpeza pedido.json": o processo elevado. Só aceita o arquivo de pedido do
    /// lugar fixo e só os itens com administrador da lista. Grava progresso e resultado ao lado.
    /// </summary>
    public static int RunElevated(string requestPath)
    {
        try
        {
            if (!string.Equals(Path.GetFullPath(requestPath), RequestPath, StringComparison.OrdinalIgnoreCase)) return 2;
            if (!SafeFolder()) return 3;
            var req = ParseRequest(File.ReadAllText(RequestPath));
            if (req is null) return 4;
            var (id, items) = req.Value;
            var done = new JsonArray();
            void Progress(string? current, long bytes) => WriteAtomic(ProgressPath, new JsonObject
            {
                ["id"] = id, ["atual"] = current, ["liberado"] = bytes, ["feitos"] = done.DeepClone(),
            });
            Progress(items.FirstOrDefault()?.Id, 0);
            foreach (var item in items)
            {
                var last = DateTime.MinValue;
                var r = Clean(item, b =>
                {
                    if ((DateTime.UtcNow - last).TotalSeconds < 1) return;
                    last = DateTime.UtcNow;
                    Progress(item.Id, b);
                }, CancellationToken.None);
                done.Add(ToJson(r));
                Progress(null, 0);
            }
            WriteAtomic(ResultPath, new JsonObject { ["id"] = id, ["resultados"] = done });
            return 0;
        }
        catch { return 1; }
    }

    /// <summary>A pasta da conversa existe e não é um atalho para outro lugar (o processo elevado escreve nela).</summary>
    private static bool SafeFolder()
    {
        try
        {
            for (var d = new DirectoryInfo(Folder); d is not null && d.Parent is not null; d = d.Parent)
                if (d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            return Directory.Exists(Folder);
        }
        catch { return false; }
    }

    public static JsonObject ToJson(CleanResult r) => new()
    {
        ["item"] = r.Id, ["liberado"] = r.Bytes, ["arquivos"] = r.Files, ["pulados"] = r.Skipped, ["nota"] = r.Note,
    };

    public static CleanResult? FromJson(JsonNode? n)
    {
        try
        {
            if (n is not JsonObject o || o["item"]?.GetValue<string>() is not { } id || Find(id) is null) return null;
            return new CleanResult(id, o["liberado"]?.GetValue<long>() ?? 0, o["arquivos"]?.GetValue<int>() ?? 0,
                o["pulados"]?.GetValue<int>() ?? 0, o["nota"]?.GetValue<string>());
        }
        catch { return null; }
    }

    /// <summary>Lê um JSON do processo elevado, se for deste pedido.</summary>
    public static JsonObject? ReadFor(string path, string id)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonNode.Parse(File.ReadAllText(path)) is JsonObject o && o["id"]?.GetValue<string>() == id ? o : null;
        }
        catch { return null; } // ainda sendo escrito: lê na próxima
    }

    private static void WriteAtomic(string path, JsonNode node)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    /// <summary>"CylWin.exe --limpeza-simular saida.txt": só mede cada item e grava a lista (não apaga nada).</summary>
    public static int Simulate(string output)
    {
        var sb = new StringBuilder();
        long total = 0;
        foreach (var item in Items)
        {
            var r = Measure(item);
            total += r.Bytes;
            string app = BlockingApp(item) is { } a ? $" (aberto: {a})" : "";
            sb.AppendLine($"{item.Id,-24} {Size(r.Bytes),10} {r.Files,8} arquivos{(item.Admin ? "  [admin]" : "")}{app}{(r.Note is null ? "" : "  " + r.Note)}");
        }
        sb.AppendLine($"{"total",-24} {Size(total),10}");
        File.WriteAllText(output, sb.ToString(), new UTF8Encoding(false));
        return 0;
    }

    private static readonly System.Globalization.CultureInfo PtBr = new("pt-BR");

    /// <summary>"0 B", "820 KB", "1,2 GB".</summary>
    public static string Size(long bytes)
    {
        double b = bytes;
        if (b < 1024) return $"{bytes} B";
        if (b < 1024 * 1024) return $"{(b / 1024).ToString("0", PtBr)} KB";
        if (b < 1024L * 1024 * 1024) return $"{(b / 1024 / 1024).ToString(b < 10L * 1024 * 1024 ? "0.0" : "0", PtBr)} MB";
        return $"{(b / 1024 / 1024 / 1024).ToString("0.0", PtBr)} GB";
    }

    // ---------------- Lixeira ----------------

    [StructLayout(LayoutKind.Sequential)] // 64 bits: alinhamento padrão (cbSize = 24)
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);
}
