# Cyl Win — contexto para o Claude

Leia isto inteiro antes de mexer. Responda sempre em português do Brasil, com acentos.

## O que é

O Cyl Win é a "casca" do Windows 10 do Marcelo, feita em **WPF / .NET 8** (single-file, framework-dependent):

- uma **barra no topo** com 3 ilhas:
  - **Sistema** (modal Desempenho do PC), app do Claude e **monitor do Claude Code**;
  - **Spotify**: capa, música e artista, progresso, anterior / tocar / próxima;
  - **bandeja**, rede, volume (com mixer por app), notificações, data e hora, clima.
- uma **dock embaixo**, que substitui a barra de tarefas do Windows: botão "Iniciar", apps fixados e abertos, prévia das janelas.

A barra se esconde e aparece com o mouse. Pode ser fixada.

- Código: `src\CylWin`. Visão geral antiga em `docs\ROADMAP.md`.
- Repositório: `github.com/cellixx7/Cyl-Win`, branch `claude/project-thread-4izaqq`.
- O app roda a partir de `D:\Projetos\Cyl-Win\publish`. Há também um processo `CylWin.exe --vigia PID` que devolve a barra do Windows se o app morrer.

## Como compilar e atualizar (importante)

- **Nunca** abra, feche ou mate o CylWin.exe na mão.
- Rode `scripts\build-and-update.ps1`. Ele faz, nesta ordem:
  1. publica em `publish-next`;
  2. roda `CylWin.exe --autoteste` (monta as telas sem mostrar e grava `%TEMP%\cylwin-autoteste.txt`);
  3. só se o autoteste passar, grava o `update.ready`. O app aberto então se troca sozinho.
- Para conferir a troca: o processo novo (`--atualizado`) tem PID novo e há um `--vigia` com esse PID.
- dotnet: `C:\Program Files\dotnet\dotnet.exe`. Não há Python no PC.
- Mensagem de commit com aspas: use `git commit -F arquivo` (o PowerShell 5.1 quebra os argumentos).
- PowerShell 5.1: não use `Get-Content` / `Set-Content` em arquivos com acento (corrompe a codificação).
- Versão em `src\CylWin\CylWin.csproj` (`<Version>`). Suba a versão a cada entrega.

## Design system "Obsidiana roxa" (aprovado pelo Marcelo)

- **Cores só em `Theme\Tokens.xaml`.** Nenhum hex solto no código. Destaque roxo `#A78BFA`; dá para trocar pelo `"accent"` do config.json.
- Números (raios 5 / 7 / 12, espaços, tipos, movimento, sombras) em `Theme.cs`.
- **Ícones:** só os de traço próprios, em `Theme\Icons.xaml` (StreamGeometry `I.Nome`). Use `LineIcon.Of("Nome")`. Nada de emoji nem de MDL2 novo.
- **Componentes** em `Theme\Components.cs`: `Island`, `Card`, `Badge` (Normal / Atenção / Crítico), `StatRow` (barra de 20 células), `IconButton`, `GlassSurface`, `Motion.Enter`.
- **Textos** em português claro e didático. Outras pessoas usam o PC: nada de jargão; títulos em frase, não em caixa alta.
- **Fontes:** hoje `Font.Ui` = Segoe UI e `Font.Mono` = Consolas (placeholders). Veja a tarefa das fontes no prompt inicial.

## Partes do código que mais importam

| Arquivo | O que faz |
|---|---|
| `TopBar.xaml(.cs)` | barra, popups por hover (`HoverOpen`, 300 ms com a borda acendendo), menu do botão direito |
| `TopBar.Fit.cs` | o que some quando a barra fica estreita. Invalida a árvore (`Dirty()`) antes de medir |
| `TopBar.Hub.cs`, `HubStatus.cs`, `HubView.cs`, `HubWidget.cs` | monitor do Cyl Code Hub (ver abaixo) |
| `TopBar.Claude.cs` | painel antigo "Nova sessão no terminal…" (pastas, modelo, permissão) |
| `TaskDock.cs`, `ThumbPreview.cs`, `AppWindows.cs` | dock e prévias |
| `Glass.cs` | `GlassBorder` e `ShadowWindow` (sombra em janela separada, com peças para as 3 ilhas) |
| `Config.cs` | `%APPDATA%\CylWin\config.json` |
| `Program.cs` | `--vigia`, `--autoteste`; o autoteste também gera `%TEMP%\cylwin-hub-amostra.png` |

## Cyl Code Hub (o outro projeto, ligado a este)

- **Onde:** `D:\Projetos\Cyl-Code-Hub`, branch `main`, ainda **sem remoto no GitHub**.
- **O que é:** app WPF com vários Claude Code em terminais embutidos (ConPTY) e um **orquestrador** que cria e gerencia **trabalhadores** pelo MCP `cylhub`, servido no HTTP local do próprio Hub. O estado de cada Claude chega pelos hooks.
- **Como abrir:** `publish\CylCodeHub.exe --pasta "D:\Projetos\X"` abre o Hub, ou traz para a frente já naquele projeto.
- **Autoteste:** `CylCodeHub.exe --autoteste <pasta> <saida>`. Com `CYLHUB_TESTE_ORQ=1`, testa orquestrador → trabalhador usando haiku.
- **Ponte com o Cyl Win (desde o Hub 0.2.0):** o Hub grava `%APPDATA%\CylCodeHub\run\status.json`, com os projetos rodando, o estado e a atividade de cada Claude, tokens, contexto e etapas do TodoWrite. O Cyl Win lê esse arquivo com FileSystemWatcher. **Se mudar o formato de um lado, mude o outro.**
- **Atualizar com o Hub aberto:** renomeie `CylCodeHub.exe` e `.dll` de `publish` para `.antigo` e copie os novos. Ou feche o Hub antes.

## Decisões do Marcelo (valem até ele mudar)

- **Sem** lançador no Alt+Espaço.
- **Sem e-mail** na barra.
- **Agenda:** se ela atualizar, está ótimo. O vínculo com a conta Google (OAuth, usuário de teste no Google Cloud) fica para depois; ele pode passar a usar só um calendário normal. Não gaste tempo nisso agora.
- **Sem** IA local e **sem** voz.
- **Sem** PawnIO. Inicia com o Windows pela Tarefa Agendada (`scripts\instalar-inicio.ps1`; desfaz com `scripts\remover-inicio.ps1`).
- Não mude configurações do Windows além do que for pedido.
- **Nunca teste de verdade** Desligar, Reiniciar, Suspender ou Bloquear.
- **Segredos nunca no repositório, nem repetidos em mensagens:** o JSON do cliente OAuth (`%APPDATA%\CylWin\google-client.json`), o token e os links secretos `.ics` da agenda.
- **Prints de tela:** recorte só o que interessa. Não podem aparecer e-mails, abas ou conteúdo pessoal. Os `docs\auditoria\*.png` antigos ficam fora do git por isso.
- **Commits:** só no branch acima. **Push só quando o Marcelo pedir** (o prompt inicial já pede o primeiro).

## O que falta (ordem sugerida)

- **Parte 0:**
  - tela de configurações (o que hoje só se muda no config.json: atraso do hover, cor de destaque, ícone de rede, clima, largura da barra e da dock);
  - temas (claro e escuro, cor de destaque).
- **Parte 1:**
  - segundo monitor e DPI;
  - módulos (ligar e desligar ilhas);
  - histórico da área de transferência;
  - janelas lado a lado;
  - modo foco ou jogo.
- **Parte 2:**
  - timers enxutos e tema claro;
  - captura de tela;
  - widgets na área de trabalho;
  - status de rede e serviços;
  - instalador e backup;
  - notificações próprias.
- **Parte 3:**
  - log e testes;
  - ícones do menu;
  - "música · artista";
  - configurações finas.
- **Não verificado na tela real até agora:**
  - modal Sistema;
  - popups de clima, mixer e agenda;
  - arrastar na dock;
  - prévia das janelas;
  - o painel e o widget do monitor do Claude Code.
- Antes de cada entrega: build-and-update, autoteste ok, commit com mensagem em português, e um resumo curto do que mudou e do que não deu para testar.
