# Cyl Code Hub

Vários Claude Code numa janela só, no visual do Cyl Win, com um **orquestrador** que entende o pedido e distribui o trabalho para **trabalhadores**, cada um no seu terminal.

## Como funciona

- **Projetos** (lateral): cada projeto é uma pasta. O `+` abre a lista de `D:\Projetos` (busca digitando, Enter abre) ou "Procurar outra pasta…".
- **Terminais de verdade**: cada Claude roda num terminal embutido (o mesmo motor do Windows Terminal, via ConPTY). Dá para digitar em qualquer um a qualquer momento.
- **Orquestrador**: um Claude por projeto que recebe as ferramentas do Hub (servidor MCP local `cylhub`):
  `criar_trabalhador`, `enviar_mensagem`, `listar_trabalhadores`, `aguardar`, `ler_resultado`, `encerrar_trabalhador`.
  Ele lê só o `RESUMO:` que cada trabalhador escreve no fim das respostas, o que economiza tokens.
- **Autonomia mista**: até N trabalhadores (Configurações, padrão 3) ele abre sozinho; acima disso aparece uma faixa amarela pedindo sua aprovação. Você também pode abrir trabalhadores à mão (`+ Trabalhador`) e falar direto com qualquer um.
- **Guia de contexto** (botão `Guia`): texto livre do projeto que vai no prompt do orquestrador, mais a preferência de isolamento. No modo automático ele pontua cada tarefa: mesmos arquivos que outro trabalhador (+2), tarefa grande ou arriscada (+1), várias tarefas de código em paralelo (+1), só leitura (−2), precisa de node_modules/.env (−1), resultado precisa aparecer direto na pasta (−1), tarefa pequena (−1). Soma > 0 → **worktree** (cópia isolada do git, branch própria); senão, **pasta compartilhada**. Pasta sem git é sempre compartilhada.
- **Avisos**: o Hub recebe os hooks de cada Claude (`SessionStart`, `UserPromptSubmit`, `PreToolUse`, `Stop`, `Notification`) por `curl.exe` num servidor só em `127.0.0.1` com segredo no caminho. O ponto de cada bloco mostra o estado (ciano trabalhando, amarelo esperando você, verde terminou). Quando um trabalhador termina e o orquestrador está parado, o Hub escreve um aviso `[Cyl Hub]` no terminal dele (dá para desligar).
- **Fechou, não perdeu**: fechar um Claude ou o Hub não apaga nada; o bloco vira "Retomar" (`claude --resume`). "Abrir no PowerShell" leva a mesma conversa para fora do Hub.

## Arquivos

- Configuração: `%APPDATA%\CylCodeHub\config.json` (projetos, Claudes, guia, preferências).
- Arquivos de cada sessão (hooks e MCP): `%APPDATA%\CylCodeHub\run\`.

## Compilar

```powershell
& "C:\Program Files\dotnet\dotnet.exe" publish src\CylCodeHub -c Release -o publish
```

O executável fica em `publish\CylCodeHub.exe`. `CylCodeHub.exe --pasta "D:\Projetos\X"` abre (ou traz para a frente, se já estiver aberto) já naquele projeto.

Autoteste (abre um Claude de verdade com o Haiku, grava prints e relatório): `CylCodeHub.exe --autoteste <pasta> <saida>`; com a variável `CYLHUB_TESTE_ORQ=1`, testa o orquestrador criando um trabalhador.
