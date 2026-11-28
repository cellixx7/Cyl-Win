using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EasyWindowsTerminalControl;

namespace CylCodeHub;

public enum AgentState { Stopped, Starting, Idle, Working, NeedsYou, Done }

/// <summary>
/// Um Claude rodando (ou parado) dentro do Hub: o processo no pseudoconsole, o estado que chega
/// pelos hooks e o último resultado lido do histórico da conversa.
/// </summary>
internal sealed class AgentSession
{
    public ProjectInfo Project { get; }
    public AgentInfo Info { get; }
    public AgentState State { get; private set; } = AgentState.Stopped;
    /// <summary>Texto curto do que está fazendo agora ("Edit TopBar.xaml", "pediu permissão"...).</summary>
    public string Activity { get; private set; } = "";
    public TermPTY? Term { get; private set; }
    public string? TranscriptPath { get; private set; }
    /// <summary>Terminou uma resposta e o orquestrador ainda não foi avisado.</summary>
    public bool PendingNotice { get; set; }
    public DateTime StateSince { get; private set; } = DateTime.Now;
    public int Pid { get; private set; }

    /// <summary>As etapas da lista de tarefas dele (TodoWrite): texto e "pending" / "in_progress" / "completed".</summary>
    public List<(string Text, string Status)> Todos { get; private set; } = new();
    /// <summary>Tokens gastos na conversa (entrada nova + saída + escrita de cache), somados do histórico.</summary>
    public long Tokens { get; private set; }
    /// <summary>Tamanho do contexto na última resposta (o que ele "lembra" agora).</summary>
    public long ContextTokens { get; private set; }
    public string? ModelUsed { get; private set; }

    public event Action<AgentSession>? Changed;
    public event Action<AgentSession>? Exited;
    /// <summary>Uma resposta terminou (Stop) ou ele pediu algo ao usuário (Notification).</summary>
    public event Action<AgentSession>? Finished;

    public AgentSession(ProjectInfo project, AgentInfo info)
    {
        Project = project;
        Info = info;
    }

    public bool Running => Term is not null && State != AgentState.Stopped;

    // ---------------- iniciar ----------------

    public static string? ClaudeExe()
    {
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try
            {
                foreach (var name in new[] { "claude.exe", "claude.cmd" })
                {
                    string p = Path.Combine(dir.Trim(), name);
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Monta a linha de comando e os arquivos (hooks, MCP). Quem inicia o processo é o controle do
    /// terminal, quando aparece na tela (assim já nasce no tamanho certo).
    /// </summary>
    public (TermPTY term, string cmd, string cwd) Prepare(HubServer server, Settings s, string? firstPrompt)
    {
        string exe = ClaudeExe() ?? throw new InvalidOperationException("Não achei o claude.exe (nem em ~\\.local\\bin, nem no PATH).");
        // só retoma se a conversa foi salva de fato; se o Claude fechou antes da primeira mensagem
        // (ou a pasta não foi confiada), "--resume" dá "No conversation found" — aí começa de novo
        bool resume = Info.Started && HasConversation();
        if (Info.Started && !resume) { Info.SessionId = Guid.NewGuid().ToString(); TranscriptPath = null; }
        string? oldCwd = Info.Cwd is { } c && Directory.Exists(c) ? c : null;
        string cwd = (resume || Info.Started) && oldCwd is not null ? oldCwd : Project.Folder;

        var args = new List<string>();
        if (resume) { args.Add("--resume"); args.Add(Info.SessionId); }
        else
        {
            args.Add("--session-id"); args.Add(Info.SessionId);
            // worktree já criado numa tentativa anterior: entra nele em vez de criar outro
            bool inOldWorktree = oldCwd is not null && !string.Equals(Path.GetFullPath(oldCwd).TrimEnd('\\'), Path.GetFullPath(Project.Folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (Info.Isolation == "worktree" && !inOldWorktree && Guide.IsGitRepo(Project.Folder)) { args.Add("--worktree"); args.Add(SafeName(Info.Name)); }
        }
        args.Add("--name"); args.Add(Info.Orchestrator ? $"Cyl · orquestrador · {Project.Name}" : $"Cyl · {Info.Name}");
        args.Add("--settings"); args.Add(WriteSettings(server));
        args.Add("--append-system-prompt");
        args.Add(Info.Orchestrator ? Guide.Orchestrator(Project, s) : Guide.Worker(Project, Info));
        if (Info.Orchestrator) { args.Add("--mcp-config"); args.Add(WriteMcp(server)); }
        string? model = Info.Model is { Length: > 0 } m ? m : (Info.Orchestrator ? s.OrchestratorModel : s.WorkerModel);
        if (!string.IsNullOrWhiteSpace(model)) { args.Add("--model"); args.Add(model); }
        string? perm = Info.Permission is { Length: > 0 } pm ? pm : (Info.Orchestrator ? s.OrchestratorPermission : s.WorkerPermission);
        if (!string.IsNullOrWhiteSpace(perm)) { args.Add("--permission-mode"); args.Add(perm); }
        if (!resume && !string.IsNullOrWhiteSpace(firstPrompt)) args.Add(PromptArg(firstPrompt));

        string cmd = Quote(exe) + " " + string.Join(" ", args.Select(Quote));

        var term = new TermPTY();
        Term = term;
        Info.Started = true;
        SetState(AgentState.Starting, "iniciando");
        term.TermReady += (_, _) => Watch(term);
        // sem SessionStart em alguns segundos: quase sempre é a pergunta "confia nesta pasta?"
        Task.Delay(6000).ContinueWith(_ =>
        {
            if (Term == term && State == AgentState.Starting)
                SetState(AgentState.NeedsYou, "confirme no terminal (confiar na pasta?)");
        });
        return (term, cmd, cwd);
    }

    /// <summary>Acompanha o processo para saber quando ele fecha.</summary>
    private void Watch(TermPTY term)
    {
        Process? proc = null;
        try
        {
            if (term.Process is EasyWindowsTerminalControl.Internals.ProcessFactory.WrappedProcess wp)
            {
                Pid = wp.Pid;
                proc = Process.GetProcessById(wp.Pid);
                proc.EnableRaisingEvents = true;
                proc.Exited += (_, _) => Gone(term);
                if (proc.HasExited) Gone(term);
                return;
            }
        }
        catch { }
        Gone(term);
    }

    private void Gone(TermPTY term)
    {
        if (Term != term) return;
        Term = null;
        Pid = 0;
        SetState(AgentState.Stopped, "parado");
        Exited?.Invoke(this);
    }

    /// <summary>O terminal não chegou a abrir (erro ao iniciar).</summary>
    public void Failed(TermPTY term, string why)
    {
        if (Term != term) return;
        Term = null;
        SetState(AgentState.Stopped, why);
        Exited?.Invoke(this);
    }

    /// <summary>Fecha o Claude (mata a árvore do processo) e solta o terminal.</summary>
    public void Stop()
    {
        var term = Term;
        if (term is null) return;
        try { term.Process?.Kill(true); } catch { }
        try { term.CloseStdinToApp(); } catch { }
    }

    /// <summary>Digita no terminal como se fosse o usuário e aperta Enter.</summary>
    public bool Type(string text)
    {
        var term = Term;
        if (term is null) return false;
        // uma linha só: Enter no meio enviaria a mensagem pela metade
        string line = string.Join("  ", text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        try
        {
            term.WriteToTerm(line);
            Task.Delay(250).ContinueWith(_ => { try { term.WriteToTerm("\r"); } catch { } });
            return true;
        }
        catch { return false; }
    }

    // ---------------- hooks ----------------

    public void OnHook(JsonObject e)
    {
        string ev = e["hook_event_name"]?.GetValue<string>() ?? "";
        if (e["transcript_path"]?.GetValue<string>() is { Length: > 0 } tp) TranscriptPath = tp;
        if (e["cwd"]?.GetValue<string>() is { Length: > 0 } cwd && ev == "SessionStart") Info.Cwd = cwd;

        switch (ev)
        {
            case "SessionStart":
                SetState(AgentState.Idle, "pronto para receber");
                break;
            case "UserPromptSubmit":
                SetState(AgentState.Working, "pensando");
                break;
            case "PreToolUse":
                if (e["tool_name"]?.GetValue<string>() == "TodoWrite" && e["tool_input"]?["todos"] is JsonArray todos)
                    Todos = todos.OfType<JsonObject>()
                        .Select(t => (t["content"]?.GetValue<string>() ?? "", t["status"]?.GetValue<string>() ?? "pending"))
                        .Where(t => t.Item1.Length > 0).ToList();
                ReadUsage();
                SetState(AgentState.Working, ToolText(e));
                break;
            case "Stop":
                ReadUsage();
                // a última resposta às vezes ainda não foi gravada no histórico: lê de novo daqui a pouco
                Task.Delay(1500).ContinueWith(_ => { ReadUsage(); Changed?.Invoke(this); });
                SetState(AgentState.Done, "terminou a resposta");
                if (e["last_assistant_message"]?.GetValue<string>() is { Length: > 0 } last) _lastMessage = last;
                else _lastMessage = null;
                PendingNotice = true;
                Finished?.Invoke(this);
                break;
            case "Notification":
                string msg = e["message"]?.GetValue<string>() ?? "";
                // "esperando sua entrada" depois de terminar não muda nada; permissão sim
                if (msg.Contains("permission", StringComparison.OrdinalIgnoreCase) || msg.Contains("permiss", StringComparison.OrdinalIgnoreCase))
                {
                    SetState(AgentState.NeedsYou, "pediu permissão");
                    PendingNotice = true;
                    Finished?.Invoke(this);
                }
                else if (State == AgentState.Working)
                {
                    SetState(AgentState.NeedsYou, "esperando você");
                }
                break;
            case "SessionEnd":
                break;
        }
    }

    private static string ToolText(JsonObject e)
    {
        string tool = e["tool_name"]?.GetValue<string>() ?? "ferramenta";
        var input = e["tool_input"] as JsonObject;
        string? detail = null;
        foreach (var k in new[] { "file_path", "path", "command", "pattern", "description", "url" })
            if (input?[k] is JsonValue v && v.TryGetValue<string>(out var str) && str.Length > 0) { detail = str; break; }
        if (detail is null) return tool;
        if (detail.Contains('\\') || detail.Contains('/')) detail = Path.GetFileName(detail.TrimEnd('\\', '/')) is { Length: > 0 } f ? f : detail;
        detail = detail.Replace('\n', ' ');
        if (detail.Length > 48) detail = detail[..47] + "…";
        return $"{tool} {detail}";
    }

    private void SetState(AgentState s, string activity)
    {
        if (s != State) StateSince = DateTime.Now;
        State = s;
        Activity = activity;
        Changed?.Invoke(this);
    }

    public void MarkSeen()
    {
        if (State == AgentState.Done) SetState(AgentState.Idle, "pronto");
    }

    // ---------------- consumo ----------------

    private long _usageOffset;
    private string? _usagePath;
    private readonly Dictionary<string, long> _perMessage = new();

    /// <summary>
    /// Lê só o trecho novo do histórico e soma o "usage" de cada resposta (a mesma resposta aparece
    /// em várias linhas com o mesmo id: vale a última). Barato: guarda até onde já leu.
    /// </summary>
    private void ReadUsage()
    {
        lock (_perMessage) ReadUsageLocked();
    }

    private void ReadUsageLocked()
    {
        string? path = TranscriptPath;
        if (path is null || !File.Exists(path)) return;
        if (path != _usagePath) { _usagePath = path; _usageOffset = 0; _perMessage.Clear(); }
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < _usageOffset) { _usageOffset = 0; _perMessage.Clear(); }
            fs.Seek(_usageOffset, SeekOrigin.Begin);
            var buf = new byte[fs.Length - _usageOffset];
            int read = 0;
            while (read < buf.Length) { int n = fs.Read(buf, read, buf.Length - read); if (n <= 0) break; read += n; }
            int end = read == 0 ? -1 : Array.LastIndexOf(buf, (byte)'\n', read - 1);
            if (end < 0) return; // linha ainda pela metade
            _usageOffset += end + 1;
            foreach (var line in Encoding.UTF8.GetString(buf, 0, end).Split('\n'))
            {
                if (!line.Contains("\"usage\"")) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (!doc.RootElement.TryGetProperty("message", out var msg) || !msg.TryGetProperty("usage", out var u)) continue;
                    long N(string k) => u.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
                    long input = N("input_tokens"), output = N("output_tokens"), write = N("cache_creation_input_tokens"), cached = N("cache_read_input_tokens");
                    string id = msg.TryGetProperty("id", out var idv) ? idv.GetString() ?? line.GetHashCode().ToString() : line.GetHashCode().ToString();
                    _perMessage[id] = input + output + write;
                    ContextTokens = input + write + cached + output;
                    if (msg.TryGetProperty("model", out var m) && m.GetString() is { Length: > 0 } ms && !ms.StartsWith('<')) ModelUsed = ms;
                }
                catch { }
            }
            Tokens = _perMessage.Values.Sum();
        }
        catch { }
    }

    // ---------------- resultado ----------------

    private string? _lastMessage;

    /// <summary>O texto da última resposta. Com resumo=true, só a seção RESUMO (se houver).</summary>
    public string LastResult(bool summaryOnly)
    {
        string text = _lastMessage ?? ReadLastAssistant() ?? "";
        if (text.Length == 0) return "(ainda sem resposta)";
        if (summaryOnly)
        {
            int i = text.LastIndexOf("RESUMO", StringComparison.OrdinalIgnoreCase);
            if (i >= 0) return text[i..].Trim();
            return text.Length > 1500 ? "…" + text[^1500..] : text;
        }
        return text.Length > 12000 ? "…" + text[^12000..] : text;
    }

    private string? ReadLastAssistant()
    {
        string? path = TranscriptPath ?? GuessTranscript();
        if (path is null || !File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, fs.Length - 4 * 1024 * 1024);
            fs.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            if (start > 0) reader.ReadLine();
            // junta os textos do assistente depois da última mensagem do usuário (com texto)
            var texts = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                if (!line.Contains("\"type\":\"assistant\"") && !line.Contains("\"type\":\"user\"")) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    string type = root.GetProperty("type").GetString() ?? "";
                    if (!root.TryGetProperty("message", out var msg) || !msg.TryGetProperty("content", out var content)) continue;
                    if (type == "user")
                    {
                        bool human = content.ValueKind == JsonValueKind.String ||
                                     (content.ValueKind == JsonValueKind.Array && content.EnumerateArray().Any(b => b.TryGetProperty("type", out var t) && t.GetString() == "text"));
                        if (human) texts.Clear();
                        continue;
                    }
                    if (content.ValueKind != JsonValueKind.Array) continue;
                    foreach (var block in content.EnumerateArray())
                        if (block.TryGetProperty("type", out var t) && t.GetString() == "text" && block.TryGetProperty("text", out var tx))
                            texts.Add(tx.GetString() ?? "");
                }
                catch { }
            }
            return texts.Count == 0 ? null : string.Join("\n\n", texts).Trim();
        }
        catch { return null; }
    }

    /// <summary>A conversa existe em disco e tem pelo menos uma mensagem (é o que o --resume exige).</summary>
    private bool HasConversation()
    {
        string? path = TranscriptPath is { } tp && File.Exists(tp) ? tp : GuessTranscript();
        if (path is null) return false;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            string? line;
            while ((line = r.ReadLine()) is not null)
                if (line.Contains("\"type\":\"user\"") || line.Contains("\"type\":\"assistant\"")) return true;
        }
        catch { }
        return false;
    }

    private string? GuessTranscript()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
        try
        {
            if (!Directory.Exists(root)) return null;
            return Directory.EnumerateFiles(root, Info.SessionId + ".jsonl", SearchOption.AllDirectories).FirstOrDefault();
        }
        catch { return null; }
    }

    // ---------------- arquivos de configuração ----------------

    private string WriteSettings(HubServer server)
    {
        string url = $"{server.Base}/hook/{Info.Id}";
        // curl.exe vem com o Windows 10; -m 3 para nunca travar o Claude se o Hub fechar
        string cmd = $"curl.exe -s -m 3 -X POST -H \"Content-Type: application/json\" --data-binary @- {url}";
        JsonArray Hook(string? matcher = null)
        {
            var entry = new JsonObject { ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = cmd, ["timeout"] = 5 }) };
            if (matcher is not null) entry["matcher"] = matcher;
            return new JsonArray(entry);
        }
        var hooks = new JsonObject
        {
            ["SessionStart"] = Hook(),
            ["UserPromptSubmit"] = Hook(),
            ["PreToolUse"] = Hook("*"),
            ["Stop"] = Hook(),
            ["Notification"] = Hook(),
        };
        var settings = new JsonObject { ["hooks"] = hooks };
        if (Info.Orchestrator)
            settings["permissions"] = new JsonObject { ["allow"] = new JsonArray("mcp__cylhub") };

        string file = Path.Combine(Config.RunDir, Info.Id + ".settings.json");
        File.WriteAllText(file, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return file;
    }

    private string WriteMcp(HubServer server)
    {
        var mcp = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["cylhub"] = new JsonObject { ["type"] = "http", ["url"] = $"{server.Base}/mcp/{Info.Id}" },
            },
        };
        string file = Path.Combine(Config.RunDir, Info.Id + ".mcp.json");
        File.WriteAllText(file, mcp.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return file;
    }

    /// <summary>Tarefas muito longas vão para um arquivo e o prompt só aponta para ele.</summary>
    private string PromptArg(string prompt)
    {
        if (prompt.Length <= 6000) return prompt;
        string file = Path.Combine(Config.RunDir, Info.Id + ".tarefa.md");
        File.WriteAllText(file, prompt);
        return $"Sua tarefa está descrita no arquivo {file}. Leia e execute.";
    }

    public static string SafeName(string name)
    {
        var sb = new StringBuilder();
        foreach (char ch in name.Trim().ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(ch) && ch < 128 ? ch : '-');
        string s = sb.ToString().Trim('-');
        while (s.Contains("--")) s = s.Replace("--", "-");
        return s.Length == 0 ? "trabalhador" : s;
    }

    /// <summary>Aspas no padrão do Windows (CommandLineToArgvW).</summary>
    public static string Quote(string s)
    {
        if (s.Length > 0 && s.IndexOfAny(new[] { ' ', '\t', '\n', '\r', '"' }) < 0) return s;
        var b = new StringBuilder("\"");
        int slashes = 0;
        foreach (char ch in s)
        {
            if (ch == '\\') { slashes++; continue; }
            if (ch == '"') { b.Append('\\', slashes * 2 + 1); b.Append('"'); }
            else { b.Append('\\', slashes); b.Append(ch); }
            slashes = 0;
        }
        b.Append('\\', slashes * 2);
        b.Append('"');
        return b.ToString();
    }
}
