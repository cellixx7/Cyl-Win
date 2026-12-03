using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CylCodeHub;

/// <summary>Um Claude dentro de um projeto: o orquestrador ou um trabalhador.</summary>
public sealed class AgentInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public bool Orchestrator { get; set; }
    /// <summary>Id da conversa do Claude Code (para retomar com --resume).</summary>
    public string SessionId { get; set; } = Guid.NewGuid().ToString();
    /// <summary>Pasta onde ele roda de fato (a do projeto ou a do worktree).</summary>
    public string? Cwd { get; set; }
    /// <summary>O .jsonl da conversa (vem nos hooks); guardado para não precisar procurar depois.</summary>
    public string? Transcript { get; set; }
    /// <summary>"worktree" ou "compartilhada".</summary>
    public string Isolation { get; set; } = "compartilhada";
    public string? Model { get; set; }
    public string? Permission { get; set; }
    /// <summary>A tarefa que ele recebeu ao ser criado (só para mostrar).</summary>
    public string? Task { get; set; }
    /// <summary>Já rodou alguma vez (então dá para retomar a conversa).</summary>
    public bool Started { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
}

/// <summary>Um projeto: uma pasta, um guia e os Claudes que trabalham nela.</summary>
public sealed class ProjectInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Folder { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>O guia de contexto escrito por você: o que é o projeto, regras, preferências.</summary>
    public string Guide { get; set; } = "";
    /// <summary>"auto", "worktree" ou "compartilhada".</summary>
    public string IsolationPref { get; set; } = "auto";
    public List<AgentInfo> Agents { get; set; } = new();
    public DateTime LastUsed { get; set; } = DateTime.Now;
}

public sealed class Settings
{
    public string BaseFolder { get; set; } = @"D:\Projetos";
    public string OrchestratorModel { get; set; } = "";
    public string WorkerModel { get; set; } = "";
    /// <summary>Modo de permissão dos trabalhadores ("" = o padrão do Claude Code).</summary>
    public string WorkerPermission { get; set; } = "";
    public string OrchestratorPermission { get; set; } = "";
    /// <summary>O orquestrador cria até este número de trabalhadores ativos sem perguntar.</summary>
    public int AutoLimit { get; set; } = 3;
    /// <summary>Teto de Claudes rodando ao mesmo tempo (cada um pesa 150 a 250 MB).</summary>
    public int MaxRunning { get; set; } = 6;
    /// <summary>Quando um trabalhador termina, avisa o orquestrador sozinho.</summary>
    public bool NotifyOrchestrator { get; set; } = true;
    public int FontSize { get; set; } = 12;
    public List<ProjectInfo> Projects { get; set; } = new();
    public string? LastProject { get; set; }
    public double Width { get; set; } = 1320;
    public double Height { get; set; } = 820;
    public bool Maximized { get; set; }
    /// <summary>O que o X da janela faz: "perguntar" (padrão), "minimizar" (segundo plano, na bandeja) ou "fechar".</summary>
    public string CloseAction { get; set; } = CloseActions.Ask;
    /// <summary>O aviso "o Hub continua rodando" na bandeja já apareceu uma vez.</summary>
    public bool TrayHintShown { get; set; }
    /// <summary>O painel de consumo está fixado (janelinha por cima das outras); volta fixado ao abrir o Hub.</summary>
    public bool UsageWidgetPinned { get; set; }
    /// <summary>Onde o painel de consumo fixado estava (null = canto superior direito).</summary>
    public double? UsageWidgetLeft { get; set; }
    public double? UsageWidgetTop { get; set; }
}

public static class CloseActions
{
    public const string Ask = "perguntar";
    public const string Background = "minimizar";
    public const string Exit = "fechar";
}

internal static class Config
{
    public static string Dir { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CylCodeHub");
    public static string RunDir => Path.Combine(Dir, "run");
    private static string FilePath => Path.Combine(Dir, "config.json");

    /// <summary>
    /// O autoteste usa uma pasta só dele: senão, rodando com o Hub aberto, ele regravaria o config
    /// e apagaria o hub.json e o status.json do Hub de verdade ao terminar.
    /// </summary>
    public static void UseDir(string dir) => Dir = dir;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Settings Current { get; private set; } = new();

    public static void Load()
    {
        Directory.CreateDirectory(Dir);
        Directory.CreateDirectory(RunDir);
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch
        {
            try { File.Copy(FilePath, FilePath + ".quebrado", true); } catch { }
            Current = new();
        }
    }

    public static void Save()
    {
        try
        {
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}
