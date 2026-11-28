using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CylWin;

/// <summary>
/// As preferências do Cyl Win em %APPDATA%\CylWin\config.json:
///   "pinned": a barra fica fixa (não esconde)
///   "googleIcsUrls": endereços secretos iCal do Google Agenda (ou de outra agenda .ics)
/// </summary>
public static class Config
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CylWin");

    public static string FilePath { get; } = Path.Combine(Folder, "config.json");

    private static JsonObject Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject o) return o;
        }
        catch { /* arquivo com erro de digitação: usa o padrão sem apagar o do usuário */ }
        return new JsonObject();
    }

    /// <summary>Cria o arquivo com os campos vazios se ainda não existir.</summary>
    public static void EnsureFile()
    {
        Directory.CreateDirectory(Folder); // a pasta precisa existir antes de config, cache e token
        if (File.Exists(FilePath)) return;
        var o = new JsonObject { ["pinned"] = false, ["googleIcsUrls"] = new JsonArray() };
        File.WriteAllText(FilePath, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    public static bool Pinned
    {
        get => Load()["pinned"] is JsonValue v && v.TryGetValue(out bool b) && b;
        set
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var o = Load();
                if (o["googleIcsUrls"] is null) o["googleIcsUrls"] = new JsonArray();
                o["pinned"] = value;
                File.WriteAllText(FilePath, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    /// <summary>E-mail da conta Google conectada (só para mostrar no calendário).</summary>
    public static string? GoogleAccount
    {
        get => Load()["googleAccount"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        set => Set("googleAccount", value is null ? null : JsonValue.Create(value));
    }

    private static void Set(string key, JsonNode? value)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var o = Load();
            o[key] = value;
            File.WriteAllText(FilePath, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
        catch { }
    }

    /// <summary>
    /// O "ID do cliente OAuth" (tipo App para computador) baixado do Google Cloud e salvo como
    /// %APPDATA%\CylWin\google-client.json. Aceita o JSON do jeito que o Google entrega ("installed").
    /// </summary>
    public static (string id, string secret)? GoogleClient
    {
        get
        {
            try
            {
                string path = Path.Combine(Folder, "google-client.json");
                if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o) return null;
                var c = o["installed"] as JsonObject ?? o["web"] as JsonObject ?? o;
                string id = c["client_id"]?.GetValue<string>() ?? "";
                string secret = c["client_secret"]?.GetValue<string>() ?? "";
                return id.Length > 0 ? (id, secret) : null;
            }
            catch { return null; }
        }
    }

    /// <summary>Largura da barra escolhida esticando as bordas (null = padrão de 760).</summary>
    public static double? BarWidth
    {
        get => Load()["barWidth"] is JsonValue v && v.TryGetValue(out double d) && d > 0 ? d : null;
        set => Set("barWidth", value is null ? null : JsonValue.Create(value.Value));
    }

    public static string? Str(string key) => Load()[key] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    public static double? Num(string key) => Load()[key] is JsonValue v && v.TryGetValue(out double d) ? d : null;

    public static bool? Bool(string key) => Load()[key] is JsonValue v && v.TryGetValue(out bool b) ? b : null;

    /// <summary>Grava um valor simples (texto, número, sim/não; null apaga a chave).</summary>
    public static void Put(string key, object? value) => Set(key, value switch
    {
        null => null,
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        double d => JsonValue.Create(d),
        IEnumerable<string> list => new JsonArray(list.Select(u => (JsonNode?)JsonValue.Create(u)).ToArray()),
        _ => JsonValue.Create(value.ToString()),
    });

    /// <summary>Claude Code: como começa ("new", "continue" ou "resume").</summary>
    public static string ClaudeStart
    {
        get => Str("claudeStart") is "continue" or "resume" ? Str("claudeStart")! : "new";
        set => Set("claudeStart", JsonValue.Create(value));
    }

    /// <summary>Claude Code: modo de permissão ("default", "acceptEdits" ou "plan").</summary>
    public static string ClaudePermission
    {
        get => Str("claudePermission") is "acceptEdits" or "plan" ? Str("claudePermission")! : "default";
        set => Set("claudePermission", JsonValue.Create(value));
    }

    /// <summary>Claude Code: modelo ("default", "opus", "sonnet" ou "haiku").</summary>
    public static string ClaudeModel
    {
        get => Str("claudeModel") is "opus" or "sonnet" or "haiku" ? Str("claudeModel")! : "default";
        set => Set("claudeModel", JsonValue.Create(value));
    }

    /// <summary>Pasta base do painel do Claude Code (as subpastas dela viram a lista). Padrão: D:\Projetos.</summary>
    public static string ClaudeCodeRoot
    {
        get
        {
            if (Str("claudeCodeRoot") is { } s) return s;
            Set("claudeCodeRoot", JsonValue.Create(@"D:\Projetos")); // aparece no arquivo para dar para mudar
            return @"D:\Projetos";
        }
    }

    /// <summary>Pastas favoritas do Claude Code (estrela no painel).</summary>
    public static List<string> ClaudeFavorites
    {
        get => Load()["claudeFavorites"] is JsonArray arr
            ? arr.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList()
            : new List<string>();
        set => Set("claudeFavorites", new JsonArray(value.Select(u => (JsonNode?)JsonValue.Create(u)).ToArray()));
    }

    /// <summary>Pastas abertas pelo painel do Claude Code, a mais recente primeiro.</summary>
    public static List<string> ClaudeFolders
    {
        get => Load()["claudeFolders"] is JsonArray arr
            ? arr.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList()
            : new List<string>();
        set => Set("claudeFolders", new JsonArray(value.Select(u => (JsonNode?)JsonValue.Create(u)).ToArray()));
    }

    /// <summary>Mostrar a caixinha do clima ("weather": false desliga). Padrão: sim.</summary>
    public static bool WeatherEnabled => Load()["weather"]?.GetValueKind() != JsonValueKind.False;

    /// <summary>Esconder a barra de tarefas do Windows enquanto o Cyl Win roda (a dock toma o lugar). Padrão: sim.</summary>
    public static bool HideWindowsTaskbar
    {
        get => Load()["hideWindowsTaskbar"]?.GetValueKind() != JsonValueKind.False;
        set => Set("hideWindowsTaskbar", JsonValue.Create(value));
    }

    /// <summary>
    /// Apps fixados na dock, na ordem: caminho de um .lnk ou .exe, ou "aumid:ID" para apps da Store.
    /// Null = ainda não importou os fixados da barra do Windows.
    /// </summary>
    public static List<string>? DockPinned
    {
        get => Load()["dockPinned"] is JsonArray arr
            ? arr.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList()
            : null;
        set => Set("dockPinned", value is null ? null : new JsonArray(value.Select(u => (JsonNode?)JsonValue.Create(u)).ToArray()));
    }

    /// <summary>Programas (nome do .exe sem extensão) que nunca contam como tela cheia.</summary>
    public static List<string> FullscreenIgnore =>
        Load()["fullscreenIgnore"] is JsonArray arr
            ? arr.Select(x => x is JsonValue v && v.TryGetValue(out string? s) ? s : null).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList()
            : new();

    /// <summary>Largura da dock esticada pelas bordas (null = do tamanho do conteúdo).</summary>
    public static double? DockWidth
    {
        get => Load()["dockWidth"] is JsonValue v && v.TryGetValue(out double d) && d > 0 ? d : null;
        set => Set("dockWidth", value is null ? null : JsonValue.Create(value.Value));
    }

    /// <summary>Lugar do clima (padrão: Esplanada dos Ministérios, Brasília-DF).</summary>
    public static string WeatherPlace => Load()["weatherPlace"] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s : "Brasília";
    public static double WeatherLat => Load()["weatherLat"] is JsonValue v && v.TryGetValue(out double d) ? d : -15.7939;
    public static double WeatherLon => Load()["weatherLon"] is JsonValue v && v.TryGetValue(out double d) ? d : -47.8828;

    /// <summary>Mostrar o ícone de rede na barra (padrão: não).</summary>
    public static bool ShowNetworkIcon
    {
        get
        {
            if (Load()["showNetworkIcon"] is JsonValue v && v.TryGetValue(out bool b)) return b;
            Set("showNetworkIcon", JsonValue.Create(false)); // aparece no arquivo para dar para ligar
            return false;
        }
    }

    /// <summary>O cantinho "Mostrar a área de trabalho" no canto de baixo à direita (padrão: ligado).</summary>
    public static bool ShowDesktopCorner => Bool("showDesktopCorner") ?? true;

    /// <summary>Quanto tempo (ms) o mouse fica parado no item antes de abrir o modal por hover. Padrão 300.</summary>
    public static int HoverDelayMs => Delay("hoverDelayMs");

    /// <summary>Quanto tempo (ms) o mouse fica no topo da tela, com o brilho carregando, antes de a barra descer. Padrão 300.</summary>
    public static int RevealDelayMs => Delay("revealDelayMs");

    /// <summary>
    /// Lê um tempo de espera. Os padrões antigos (2000 e depois 500) passam para 300 uma vez só;
    /// um valor que você escolheu à mão fica como está.
    /// </summary>
    private static int Delay(string key)
    {
        const int Default = 300;
        var o = Load();
        string flag = key + "300";
        if (o[key] is JsonValue v && v.TryGetValue(out int ms))
        {
            if (o[flag] is null && ms is 2000 or 500)
            {
                Set(key, JsonValue.Create(Default));
                Set(flag, JsonValue.Create(true));
                return Default;
            }
            return Math.Clamp(ms, 0, 10000);
        }
        Set(key, JsonValue.Create(Default)); // aparece no arquivo para dar para mudar
        Set(flag, JsonValue.Create(true));
        return Default;
    }

    /// <summary>Ícones da bandeja fixados na barra, na ordem (nome do .exe, ex.: "discord.exe").</summary>
    public static List<string> TrayPinned
    {
        get => Load()["trayPinned"] is JsonArray arr
            ? arr.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList()
            : new List<string>();
        set => Set("trayPinned", new JsonArray(value.Select(u => (JsonNode?)JsonValue.Create(u)).ToArray()));
    }

    /// <summary>Itens marcados na Limpeza (os ids de Cleanup.Items). Null = ainda não escolheu: vale o padrão.</summary>
    public static List<string>? CleanupSelected
    {
        get => Load()["limpezaItens"] is JsonArray arr
            ? arr.Select(x => x is JsonValue v && v.TryGetValue(out string? s) ? s : null).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList()
            : null;
        set => Set("limpezaItens", value is null ? null : new JsonArray(value.Select(u => (JsonNode?)JsonValue.Create(u)).ToArray()));
    }

    /// <summary>Agendas da conta Google que você desmarcou no calendário do Cyl Win.</summary>
    public static HashSet<string> GoogleHiddenCalendars
    {
        get => Load()["googleHiddenCalendars"] is JsonArray arr
            ? arr.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        set => Set("googleHiddenCalendars", new JsonArray(value.Select(u => (JsonNode?)JsonValue.Create(u)).ToArray()));
    }

    /// <summary>Adiciona um link iCal (sem repetir). Devolve false se não conseguiu gravar.</summary>
    public static bool AddIcsUrl(string url)
    {
        var list = GoogleIcsUrls;
        if (list.Contains(url)) return true;
        list.Add(url);
        return SaveIcsUrls(list);
    }

    public static void RemoveIcsUrl(string url)
    {
        var list = GoogleIcsUrls;
        if (list.Remove(url)) SaveIcsUrls(list);
    }

    private static bool SaveIcsUrls(List<string> list)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var o = Load();
            o["googleIcsUrls"] = new JsonArray(list.Select(u => (JsonNode?)JsonValue.Create(u)).ToArray());
            File.WriteAllText(FilePath, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            return true;
        }
        catch { return false; }
    }

    public static List<string> GoogleIcsUrls
    {
        get
        {
            if (Load()["googleIcsUrls"] is not JsonArray arr) return new();
            return arr.Select(x => x?.GetValue<string>() ?? "")
                .Select(s => s.Trim())
                .Where(s => s.StartsWith("https://") || s.StartsWith("http://") || s.StartsWith("webcal://"))
                .ToList();
        }
    }
}
