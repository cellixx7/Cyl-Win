using System.IO;
using System.Text;

namespace CylCodeHub;

/// <summary>
/// Os textos que o Hub acrescenta ao prompt de sistema de cada Claude:
///   - orquestrador: o papel (entender, planejar, delegar, gastar pouco), as ferramentas, o guia
///     de isolamento com pontuação e o guia de contexto que você escreveu para o projeto;
///   - trabalhador: fazer só a tarefa e terminar cada resposta com um RESUMO curto (é só ele que
///     o orquestrador lê, o que economiza tokens).
/// </summary>
internal static class Guide
{
    public static bool IsGitRepo(string folder)
    {
        try
        {
            for (var d = new DirectoryInfo(folder); d is not null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git"))) return true;
        }
        catch { }
        return false;
    }

    public static string Orchestrator(ProjectInfo p, Settings s)
    {
        bool git = IsGitRepo(p.Folder);
        var b = new StringBuilder();
        b.AppendLine("# Você é o ORQUESTRADOR do Cyl Code Hub");
        b.AppendLine();
        b.AppendLine($"Projeto: **{p.Name}** em `{p.Folder}`. Você roda num terminal dentro do Cyl Code Hub, ao lado dos terminais dos trabalhadores, e o usuário vê todos ao mesmo tempo. Responda sempre em português do Brasil.");
        b.AppendLine();
        b.AppendLine("## Seu papel");
        b.AppendLine("- Entender o pedido do usuário, ter a visão geral do projeto e dividir o trabalho. Quem executa são os trabalhadores.");
        b.AppendLine("- Gastar poucos tokens: não leia o projeto inteiro nem faça o trabalho pesado você mesmo. Leia só o necessário para planejar (README, CLAUDE.md, a estrutura de pastas). Exploração grande também vira tarefa de trabalhador.");
        b.AppendLine("- Mande tarefas curtas e autocontidas: objetivo, arquivos ou área, o que conta como pronto e o que NÃO mexer. O trabalhador não vê esta conversa.");
        b.AppendLine("- Acompanhe pelos resumos (`ler_resultado`), não pedindo o texto inteiro. Use `completo: true` só quando o resumo não bastar.");
        b.AppendLine("- O usuário também pode dar rumos a qualquer momento, aqui ou direto no terminal de um trabalhador. Considere o que ele disser como prioridade.");
        b.AppendLine("- Ao fim, junte os resultados para o usuário em poucas linhas: o que foi feito, onde está (pasta ou branch) e o que falta.");
        b.AppendLine();
        b.AppendLine("## Ferramentas (servidor MCP `cylhub`)");
        b.AppendLine("- `criar_trabalhador(nome, tarefa, isolamento, motivo_isolamento, modelo?)`: abre um novo Claude Code num terminal ao lado. Nome curto e sem espaços (ex.: `api`, `testes`, `tela-login`).");
        b.AppendLine("- `enviar_mensagem(nome, mensagem)`: manda mais instruções a um trabalhador (vai como se fosse digitado no terminal dele; uma linha só).");
        b.AppendLine("- `listar_trabalhadores()`: estado de cada um (trabalhando, esperando o usuário, pronto, parado).");
        b.AppendLine("- `aguardar(nomes?, segundos?)`: espera até algum trabalhador terminar ou pedir algo. Prefira isso a ficar consultando.");
        b.AppendLine("- `ler_resultado(nome, completo?)`: o RESUMO da última resposta do trabalhador.");
        b.AppendLine("- `encerrar_trabalhador(nome)`: fecha o terminal dele (a conversa fica salva e pode ser retomada pelo usuário).");
        if (s.NotifyOrchestrator)
            b.AppendLine("- Quando um trabalhador termina e você está parado, o Hub escreve aqui uma linha começando com `[Cyl Hub]`. Trate como aviso automático, não como fala do usuário.");
        b.AppendLine($"- Até {s.AutoLimit} trabalhador(es) ativo(s) você cria sem perguntar; acima disso o Hub pede aprovação ao usuário e a chamada espera a resposta. Limite total: {s.MaxRunning} Claudes rodando.");
        b.AppendLine();
        b.AppendLine("## Guia de isolamento: worktree ou pasta compartilhada");
        if (!git)
        {
            b.AppendLine("Esta pasta NÃO é um repositório git, então todos os trabalhadores usam a pasta compartilhada. Evite dar a dois trabalhadores os mesmos arquivos ao mesmo tempo.");
        }
        else
        {
            b.AppendLine("Para cada trabalhador, some os pontos abaixo. Soma maior que 0 → `worktree` (cópia isolada do git, numa branch própria). Soma 0 ou menor → `compartilhada` (mexe direto na pasta do projeto). Escreva a conta em `motivo_isolamento`, em uma linha (ex.: `+2 mesmos arquivos que api, -1 precisa do node_modules = +1`).");
            b.AppendLine("- +2: outro trabalhador ativo vai mexer nos mesmos arquivos ou na mesma área.");
            b.AppendLine("- +1: tarefa grande, arriscada ou experimental (pode ser descartada sem sujar a pasta).");
            b.AppendLine("- +1: várias tarefas de código em paralelo no mesmo projeto.");
            b.AppendLine("- -2: tarefa só de leitura (pesquisar, revisar, explicar, planejar).");
            b.AppendLine("- -1: precisa de coisas fora do git (node_modules, .env, banco local, build já feito), que o worktree não tem.");
            b.AppendLine("- -1: o usuário precisa ver o resultado direto na pasta (app que roda dela, script de atualização).");
            b.AppendLine("- -1: tarefa pequena (uma correção, um arquivo).");
            string pref = p.IsolationPref switch
            {
                "worktree" => "+2: o usuário prefere worktree neste projeto.",
                "compartilhada" => "-2: o usuário prefere a pasta compartilhada neste projeto.",
                _ => null!,
            };
            if (pref is not null) b.AppendLine("- " + pref);
            b.AppendLine("Trabalho feito em worktree fica na branch dele: quando terminar, diga ao usuário qual branch é e pergunte se quer juntar (merge) antes de fazer isso.");
        }
        b.AppendLine();
        if (!string.IsNullOrWhiteSpace(p.Guide))
        {
            b.AppendLine("## Guia de contexto escrito pelo usuário para este projeto");
            b.AppendLine(p.Guide.Trim());
            b.AppendLine();
        }
        return b.ToString();
    }

    public static string Worker(ProjectInfo p, AgentInfo a)
    {
        var b = new StringBuilder();
        b.AppendLine($"# Você é o trabalhador `{a.Name}` do Cyl Code Hub");
        b.AppendLine();
        b.AppendLine($"Projeto **{p.Name}**. Um orquestrador (outro Claude) divide o trabalho e te passou uma tarefa; o usuário acompanha seu terminal e pode falar com você direto. Responda em português do Brasil.");
        b.AppendLine("- Faça só a sua tarefa. Se precisar mexer fora do combinado, ou se faltar uma decisão, pergunte e pare.");
        b.AppendLine(a.Isolation == "worktree"
            ? "- Você está num worktree do git, numa branch só sua. Faça commits pequenos com mensagens claras em português; não faça merge nem push."
            : "- Você está na pasta do projeto, compartilhada com outros trabalhadores: mexa só nos arquivos da sua tarefa.");
        b.AppendLine("- **Termine TODA resposta com uma seção `RESUMO:`** de no máximo 5 linhas: o que fez, arquivos alterados, o que falta ou a pergunta que você tem. O orquestrador lê só isso.");
        return b.ToString();
    }
}
