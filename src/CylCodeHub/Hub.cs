using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;

namespace CylCodeHub;

/// <summary>
/// O coração do Hub: guarda os Claudes de cada projeto, recebe os hooks, atende as ferramentas
/// MCP do orquestrador e avisa o orquestrador quando um trabalhador termina.
/// A interface (MainWindow) só escuta os eventos daqui.
/// </summary>
internal sealed class Hub
{
    public HubServer Server { get; } = new();
    public Settings S => Config.Current;
    public List<AgentSession> Sessions { get; } = new();
    private readonly Dispatcher _ui;

    /// <summary>A interface precisa criar o bloco do terminal e iniciar (sessão, primeiro prompt).</summary>
    public event Action<AgentSession, string?>? LaunchRequested;
    public event Action<AgentSession>? SessionChanged;
    public event Action<AgentSession>? SessionRemoved;
    /// <summary>O orquestrador quer passar do limite: a interface mostra o pedido e responde.</summary>
    public event Action<ApprovalRequest>? ApprovalRequested;
    public event Action<string>? OpenFolderRequested;

    public Hub(Dispatcher ui)
    {
        _ui = ui;
        Server.OnHook = (id, e) => _ui.BeginInvoke(() => Find(id)?.OnHook(e));
        Server.OnMcp = (id, method, p) => _ui.InvokeAsync(() => Mcp(id, method, p)).Task.Unwrap();
        Server.OnOpen = folder => _ui.BeginInvoke(() => OpenFolderRequested?.Invoke(folder));
        Server.Start();
        WriteHubFile();
        _statusTimer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(400) };
        _statusTimer.Tick += (_, _) => { _statusTimer.Stop(); WriteStatus(); };
        SessionChanged += _ => QueueStatus();
        SessionRemoved += _ => QueueStatus();

        foreach (var p in S.Projects)
            foreach (var a in p.Agents)
                Track(new AgentSession(p, a));
    }

    private void WriteHubFile()
    {
        try
        {
            File.WriteAllText(Path.Combine(Config.RunDir, "hub.json"),
                new JsonObject { ["port"] = Server.Port, ["token"] = Server.Token, ["pid"] = Environment.ProcessId }.ToJsonString());
        }
        catch { }
    }

    // ---------------- status.json (para o Cyl Win mostrar na barra) ----------------

    private readonly DispatcherTimer _statusTimer;

    /// <summary>Junta várias mudanças seguidas numa gravação só (no máximo uma a cada 400 ms).</summary>
    private void QueueStatus() => _ui.BeginInvoke(() => { if (!_statusTimer.IsEnabled) _statusTimer.Start(); });

    /// <summary>
    /// run/status.json: os projetos com algum Claude rodando, o estado de cada um, o consumo e as
    /// etapas. Gravado com troca atômica (arquivo .tmp + Move) para quem lê nunca pegar pela metade.
    /// </summary>
    private void WriteStatus()
    {
        try
        {
            var projects = new JsonArray();
            foreach (var p in S.Projects)
            {
                var agents = Of(p).Where(a => a.Running).OrderByDescending(a => a.Info.Orchestrator).ToList();
                if (agents.Count == 0) continue;
                var list = new JsonArray();
                foreach (var a in agents)
                {
                    string model = a.Info.Model ?? (a.Info.Orchestrator ? S.OrchestratorModel : S.WorkerModel) ?? "";
                    long max = ContextMax(a);
                    list.Add(new JsonObject
                    {
                        ["name"] = a.Info.Name,
                        ["orchestrator"] = a.Info.Orchestrator,
                        ["state"] = a.State.ToString(),
                        ["activity"] = a.Activity,
                        ["since"] = a.StateSince.ToUniversalTime().ToString("o"),
                        ["task"] = a.Info.Task is { } t ? (t.Length > 200 ? t[..200] : t) : null,
                        ["isolation"] = a.Info.Isolation,
                        ["model"] = a.ModelUsed ?? (model.Length > 0 ? model : null),
                        ["tokens"] = a.Tokens,
                        ["context"] = a.ContextTokens,
                        ["contextMax"] = max,
                        ["todos"] = new JsonArray(a.Todos.Select(x => (JsonNode)new JsonObject { ["text"] = x.Text, ["status"] = x.Status }).ToArray()),
                    });
                }
                projects.Add(new JsonObject { ["id"] = p.Id, ["name"] = p.Name, ["folder"] = p.Folder, ["agents"] = list });
            }
            // nada mudou de verdade (só o horário): não regrava, para o Cyl Win não redesenhar à toa
            string sig = projects.ToJsonString();
            if (sig == _lastStatus) return;
            var root = new JsonObject { ["version"] = 1, ["pid"] = Environment.ProcessId, ["updated"] = DateTime.UtcNow.ToString("o"), ["projects"] = projects };
            string file = Path.Combine(Config.RunDir, "status.json"), tmp = file + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString());
            File.Move(tmp, file, true);
            _lastStatus = sig;
            _statusFails = 0;
        }
        catch
        {
            // quase sempre o Cyl Win lendo o arquivo neste instante: tenta de novo em 400 ms
            // (antes o erro era engolido e a mudança só saía na próxima, às vezes nunca)
            if (++_statusFails <= 10) _statusTimer.Start();
        }
    }

    private string? _lastStatus;
    private int _statusFails;

    /// <summary>Tamanho da memória da conversa: 1 milhão nos modelos "1m" (ou se já passou de 200 mil), senão 200 mil.</summary>
    public static long ContextMax(AgentSession a)
    {
        var s = Config.Current;
        string model = a.Info.Model ?? (a.Info.Orchestrator ? s.OrchestratorModel : s.WorkerModel) ?? "";
        return a.ContextTokens > 200_000 || model.Contains("1m", StringComparison.OrdinalIgnoreCase) ? 1_000_000 : 200_000;
    }

    public AgentSession? Find(string agentId) => Sessions.FirstOrDefault(s => s.Info.Id == agentId);
    public IEnumerable<AgentSession> Of(ProjectInfo p) => Sessions.Where(s => s.Project == p);
    public AgentSession? OrchestratorOf(ProjectInfo p) => Of(p).FirstOrDefault(s => s.Info.Orchestrator);
    public int RunningCount => Sessions.Count(s => s.Running);

    private void Track(AgentSession s)
    {
        Sessions.Add(s);
        s.Changed += x => SessionChanged?.Invoke(x);
        s.Exited += x => _ui.BeginInvoke(() =>
        {
            Config.Save();
            SessionChanged?.Invoke(x);
            ResolveWaiters(x.Project);
        });
        s.Finished += x => _ui.BeginInvoke(() => OnFinished(x));
    }

    // ---------------- projetos e Claudes ----------------

    public ProjectInfo OpenProject(string folder)
    {
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        var p = S.Projects.FirstOrDefault(x => string.Equals(x.Folder, folder, StringComparison.OrdinalIgnoreCase));
        if (p is null)
        {
            p = new ProjectInfo { Folder = folder, Name = Path.GetFileName(folder) is { Length: > 0 } n ? n : folder };
            S.Projects.Add(p);
        }
        p.LastUsed = DateTime.Now;
        S.LastProject = p.Id;
        Config.Save();
        return p;
    }

    public void RemoveProject(ProjectInfo p)
    {
        foreach (var s in Of(p).ToList()) RemoveAgent(s);
        S.Projects.Remove(p);
        Config.Save();
    }

    public AgentSession AddAgent(ProjectInfo p, AgentInfo a)
    {
        p.Agents.Add(a);
        var s = new AgentSession(p, a);
        Track(s);
        Config.Save();
        return s;
    }

    public void RemoveAgent(AgentSession s)
    {
        s.Stop();
        s.Project.Agents.Remove(s.Info);
        Sessions.Remove(s);
        Config.Save();
        SessionRemoved?.Invoke(s);
    }

    public string? CanStart()
    {
        if (RunningCount >= S.MaxRunning)
            return $"Já há {RunningCount} Claudes rodando (limite {S.MaxRunning}, em Configurações). Feche ou encerre um antes.";
        if (AgentSession.ClaudeExe() is null)
            return "Não achei o claude.exe (nem em ~\\.local\\bin, nem no PATH).";
        return null;
    }

    /// <summary>Pede para a interface abrir/retomar o Claude num bloco.</summary>
    public string? Launch(AgentSession s, string? firstPrompt = null)
    {
        if (s.Running) return null;
        if (CanStart() is { } err) return err;
        LaunchRequested?.Invoke(s, firstPrompt);
        return null;
    }

    public AgentSession EnsureOrchestrator(ProjectInfo p)
    {
        var o = OrchestratorOf(p);
        if (o is not null) return o;
        return AddAgent(p, new AgentInfo { Name = "orquestrador", Orchestrator = true });
    }

    public static string UniqueName(ProjectInfo p, string name)
    {
        string baseName = AgentSession.SafeName(name);
        string n = baseName;
        for (int i = 2; p.Agents.Any(a => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase)); i++) n = $"{baseName}-{i}";
        return n;
    }

    // ---------------- avisos ao orquestrador ----------------

    private void OnFinished(AgentSession s)
    {
        SessionChanged?.Invoke(s);
        if (s.Info.Orchestrator)
        {
            // o orquestrador acabou de parar: se algum trabalhador terminou nesse meio tempo, avisa agora
            DeliverNotices(s.Project);
            return;
        }
        if (ResolveWaiters(s.Project)) return;
        DeliverNotices(s.Project);
    }

    private void DeliverNotices(ProjectInfo p)
    {
        if (!S.NotifyOrchestrator) return;
        var orq = OrchestratorOf(p);
        if (orq is null || !orq.Running || orq.State is not (AgentState.Done or AgentState.Idle)) return;
        if (!Of(p).Any(w => !w.Info.Orchestrator && w.PendingNotice)) return;
        if (!_delivering.Add(p)) return; // já tem um aviso a caminho para este projeto
        // pequena pausa: o Claude acabou de parar e ainda está redesenhando a caixa de texto
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _delivering.Remove(p);
            // confere de novo: nesse 1,5 s o orquestrador pode ter voltado a trabalhar ou fechado.
            // Os avisos só são dados como entregues se o texto foi digitado de fato.
            if (!orq.Running || orq.State is not (AgentState.Done or AgentState.Idle)) return;
            var done = Of(p).Where(w => !w.Info.Orchestrator && w.PendingNotice).ToList();
            if (done.Count == 0) return;
            string list = string.Join(", ", done.Select(w => $"{w.Info.Name} ({StateText(w.State)})"));
            if (orq.Type($"[Cyl Hub] Aviso automático: {list}. Use ler_resultado para ver o resumo e decida o próximo passo."))
                foreach (var w in done) w.PendingNotice = false;
        };
        timer.Start();
    }

    private readonly HashSet<ProjectInfo> _delivering = new();

    public static string StateText(AgentState s) => s switch
    {
        AgentState.Stopped => "parado",
        AgentState.Starting => "iniciando",
        AgentState.Idle => "pronto",
        AgentState.Working => "trabalhando",
        AgentState.NeedsYou => "esperando o usuário",
        AgentState.Done => "terminou",
        _ => "",
    };

    // ---------------- aguardar ----------------

    private sealed record Waiter(ProjectInfo Project, HashSet<string>? Names, TaskCompletionSource<bool> Done);
    private readonly List<Waiter> _waiters = new();

    private bool ResolveWaiters(ProjectInfo p)
    {
        bool any = false;
        foreach (var w in _waiters.Where(w => w.Project == p).ToList())
        {
            if (Ready(p, w.Names).Count == 0) continue;
            _waiters.Remove(w);
            w.Done.TrySetResult(true);
            any = true;
        }
        return any;
    }

    private List<AgentSession> Ready(ProjectInfo p, HashSet<string>? names) =>
        Of(p).Where(w => !w.Info.Orchestrator && (names is null || names.Contains(w.Info.Name))
                         && (w.PendingNotice || (names is not null && w.State == AgentState.Stopped)))
             .ToList();

    // ---------------- MCP do orquestrador ----------------

    public sealed class ApprovalRequest
    {
        public required ProjectInfo Project { get; init; }
        public required string Name { get; init; }
        public required string Task { get; init; }
        public required string Isolation { get; init; }
        public TaskCompletionSource<bool> Answer { get; } = new();
    }

    private async Task<JsonNode?> Mcp(string agentId, string method, JsonObject? p)
    {
        var orq = Find(agentId);
        if (orq is null || !orq.Info.Orchestrator) throw new InvalidOperationException("orquestrador desconhecido");

        if (method == "tools/list") return new JsonObject { ["tools"] = Tools() };
        if (method != "tools/call") return null;

        string name = p?["name"]?.GetValue<string>() ?? "";
        var args = p?["arguments"] as JsonObject ?? new JsonObject();
        try
        {
            string text = name switch
            {
                "listar_trabalhadores" => List(orq.Project),
                "criar_trabalhador" => await Create(orq.Project, args),
                "enviar_mensagem" => Send(orq.Project, args),
                "ler_resultado" => await Read(orq.Project, args),
                "aguardar" => await Wait(orq.Project, args),
                "encerrar_trabalhador" => Close(orq.Project, args),
                _ => throw new InvalidOperationException("ferramenta desconhecida: " + name),
            };
            return Result(text, false);
        }
        catch (Exception ex)
        {
            return Result(ex.Message, true);
        }
    }

    private static JsonObject Result(string text, bool error) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = error,
    };

    private static string Str(JsonObject a, string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    private AgentSession Worker(ProjectInfo p, JsonObject args)
    {
        string n = Str(args, "nome");
        return Of(p).FirstOrDefault(s => !s.Info.Orchestrator && s.Info.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException($"Não existe trabalhador '{n}'. Use listar_trabalhadores.");
    }

    private string List(ProjectInfo p)
    {
        var ws = Of(p).Where(s => !s.Info.Orchestrator).ToList();
        if (ws.Count == 0) return "Nenhum trabalhador ainda.";
        var b = new StringBuilder();
        foreach (var w in ws)
        {
            b.Append($"- {w.Info.Name}: {StateText(w.State)}");
            if (w.State == AgentState.Working && w.Activity.Length > 0) b.Append($" ({w.Activity})");
            b.Append($" · {w.Info.Isolation}");
            if (w.PendingNotice) b.Append(" · resultado novo");
            b.AppendLine();
        }
        return b.ToString().TrimEnd();
    }

    private async Task<string> Create(ProjectInfo p, JsonObject args)
    {
        string task = Str(args, "tarefa");
        if (task.Length == 0) throw new InvalidOperationException("Falta a tarefa.");
        string name = UniqueName(p, Str(args, "nome") is { Length: > 0 } n ? n : "trabalhador");
        string iso = Str(args, "isolamento").ToLowerInvariant();
        bool git = Guide.IsGitRepo(p.Folder);
        if (iso is not ("worktree" or "compartilhada")) iso = p.IsolationPref is "worktree" or "compartilhada" ? p.IsolationPref : "compartilhada";
        if (!git) iso = "compartilhada";

        if (CanStart() is { } err) throw new InvalidOperationException(err);

        int active = Of(p).Count(s => !s.Info.Orchestrator && s.Running);
        if (active >= S.AutoLimit)
        {
            var req = new ApprovalRequest { Project = p, Name = name, Task = task, Isolation = iso };
            ApprovalRequested?.Invoke(req);
            await Task.WhenAny(req.Answer.Task, Task.Delay(TimeSpan.FromMinutes(10)));
            req.Answer.TrySetResult(false); // venceu o prazo: conta como "não" e o quadro some da tela
            if (!req.Answer.Task.Result)
                return $"O usuário não aprovou criar '{name}' agora (já há {active} trabalhadores ativos). Reaproveite um que esteja pronto com enviar_mensagem, ou espere algum terminar.";
            if (CanStart() is { } err2) throw new InvalidOperationException(err2);
        }

        var info = new AgentInfo
        {
            Name = name,
            Isolation = iso,
            Task = task,
            Model = Str(args, "modelo") is { Length: > 0 } m ? m : null,
        };
        var s = AddAgent(p, info);
        if (Launch(s, task) is { } e) throw new InvalidOperationException(e);
        string why = Str(args, "motivo_isolamento");
        return $"Trabalhador '{name}' criado ({iso}{(git ? "" : ", a pasta não é git")}). {(why.Length > 0 ? "Isolamento: " + why + ". " : "")}Ele já recebeu a tarefa. Use aguardar para saber quando terminar.";
    }

    private string Send(ProjectInfo p, JsonObject args)
    {
        var w = Worker(p, args);
        string msg = Str(args, "mensagem");
        if (msg.Length == 0) throw new InvalidOperationException("Mensagem vazia.");
        if (!w.Running)
        {
            if (Launch(w) is { } e) throw new InvalidOperationException(e);
            // retomado agora: digita quando estiver pronto. Se ele fechar antes, ou não abrir em
            // 5 min, desiste (antes o ouvinte ficava pendurado e digitava a mensagem velha numa retomada futura)
            bool waiting = true;
            void ready(AgentSession x)
            {
                if (!waiting) return;
                if (x.State is AgentState.Idle) { waiting = false; x.Changed -= ready; _ui.BeginInvoke(() => x.Type(msg)); }
                else if (x.State is AgentState.Stopped) { waiting = false; x.Changed -= ready; }
            }
            w.Changed += ready;
            Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ => _ui.BeginInvoke(() => { waiting = false; w.Changed -= ready; }));
            return $"'{w.Info.Name}' estava parado; retomei a conversa dele e a mensagem vai assim que ele abrir.";
        }
        w.PendingNotice = false;
        w.MarkSeen();
        w.Type(msg);
        return w.State == AgentState.Working
            ? $"Mensagem enviada a '{w.Info.Name}' (ele estava trabalhando; vai ler na sequência)."
            : $"Mensagem enviada a '{w.Info.Name}'.";
    }

    private async Task<string> Read(ProjectInfo p, JsonObject args)
    {
        var w = Worker(p, args);
        bool full = args["completo"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        w.PendingNotice = false;
        string head = $"[{w.Info.Name} · {StateText(w.State)}]\n";
        // pode ler até 4 MB do histórico: fora da thread da interface
        return head + await Task.Run(() => w.LastResult(!full));
    }

    private async Task<string> Wait(ProjectInfo p, JsonObject args)
    {
        HashSet<string>? names = null;
        if (args["nomes"] is JsonArray arr && arr.Count > 0)
            names = arr.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int secs = args["segundos"] is JsonValue sv && sv.TryGetValue<int>(out var si) ? Math.Clamp(si, 5, 600) : 300;

        var workers = Of(p).Where(s => !s.Info.Orchestrator).ToList();
        if (workers.Count == 0) return "Não há trabalhadores para aguardar.";

        if (Ready(p, names).Count == 0)
        {
            if (!workers.Any(w => w.Running && (names is null || names.Contains(w.Info.Name))))
                return "Nenhum desses trabalhadores está rodando.\n" + List(p);
            var waiter = new Waiter(p, names, new TaskCompletionSource<bool>());
            _waiters.Add(waiter);
            await Task.WhenAny(waiter.Done.Task, Task.Delay(TimeSpan.FromSeconds(secs)));
            _waiters.Remove(waiter);
        }
        var ready = Ready(p, names);
        foreach (var w in ready) w.PendingNotice = false;
        if (ready.Count == 0) return $"Ninguém terminou em {secs} s. Situação:\n" + List(p);
        return "Prontos para você ler (use ler_resultado):\n" +
               string.Join("\n", ready.Select(w => $"- {w.Info.Name}: {StateText(w.State)}")) + "\n\nTodos:\n" + List(p);
    }

    private string Close(ProjectInfo p, JsonObject args)
    {
        var w = Worker(p, args);
        w.Stop();
        return $"'{w.Info.Name}' encerrado. A conversa fica salva; o usuário pode retomar pelo Hub.";
    }

    private static JsonArray Tools()
    {
        static JsonObject Prop(string type, string desc) => new() { ["type"] = type, ["description"] = desc };
        static JsonObject Tool(string name, string desc, JsonObject props, params string[] required) => new()
        {
            ["name"] = name,
            ["description"] = desc,
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
            },
        };

        var iso = Prop("string", "worktree ou compartilhada, conforme o guia de isolamento (pontuação).");
        iso["enum"] = new JsonArray("worktree", "compartilhada");
        var nomes = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Só estes trabalhadores (opcional; sem isso, qualquer um)." };

        return new JsonArray(
            Tool("listar_trabalhadores", "Mostra os trabalhadores deste projeto e o estado de cada um.", new JsonObject()),
            Tool("criar_trabalhador", "Abre um novo Claude Code num terminal do Hub, já com a tarefa. Ele não vê esta conversa: a tarefa precisa ser autocontida.",
                new JsonObject
                {
                    ["nome"] = Prop("string", "Nome curto, sem espaços (ex.: api, testes, tela-login)."),
                    ["tarefa"] = Prop("string", "Objetivo, arquivos/área, o que conta como pronto e o que não mexer."),
                    ["isolamento"] = iso,
                    ["motivo_isolamento"] = Prop("string", "A conta da pontuação em uma linha."),
                    ["modelo"] = Prop("string", "Opcional: sonnet, opus, haiku... Vazio = o padrão das configurações."),
                }, "nome", "tarefa", "isolamento"),
            Tool("enviar_mensagem", "Manda mais instruções a um trabalhador (digitado no terminal dele, uma linha).",
                new JsonObject { ["nome"] = Prop("string", "Nome do trabalhador."), ["mensagem"] = Prop("string", "O texto.") }, "nome", "mensagem"),
            Tool("ler_resultado", "Lê a última resposta do trabalhador. Por padrão só a seção RESUMO (economiza tokens).",
                new JsonObject { ["nome"] = Prop("string", "Nome do trabalhador."), ["completo"] = Prop("boolean", "true para o texto inteiro.") }, "nome"),
            Tool("aguardar", "Espera até algum trabalhador terminar uma resposta ou pedir algo ao usuário. Volta antes se já houver resultado novo.",
                new JsonObject { ["nomes"] = nomes, ["segundos"] = Prop("integer", "Tempo máximo de espera (5 a 600, padrão 300).") }),
            Tool("encerrar_trabalhador", "Fecha o terminal de um trabalhador. A conversa fica salva.",
                new JsonObject { ["nome"] = Prop("string", "Nome do trabalhador.") }, "nome")
        );
    }

    public void Shutdown()
    {
        foreach (var w in _waiters) w.Done.TrySetResult(false);
        foreach (var s in Sessions) s.Stop();
        Server.Stop();
        try { File.Delete(Path.Combine(Config.RunDir, "hub.json")); } catch { }
        _statusTimer.Stop();
        try { File.Delete(Path.Combine(Config.RunDir, "status.json")); } catch { }
        Config.Save();
    }
}
