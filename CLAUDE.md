# Cyl Code Hub — contexto para o Claude

Responda sempre em português do Brasil, com acentos. O contexto completo (regras, decisões do Marcelo, como compilar) está em `D:\Projetos\Cyl-Win\CLAUDE.md`: leia antes de mexer.

- App WPF .NET 8: vários Claude Code em terminais embutidos (EasyWindowsTerminalControl / ConPTY) e um orquestrador que cria e gerencia trabalhadores pelo MCP `cylhub` (servidor HTTP local em `HubServer.cs`; os hooks chegam por `curl.exe`).
- Arquivos principais: `Hub.cs` (sessões, ferramentas MCP, avisos, `status.json`), `AgentSession.cs` (processo, hooks, consumo lido do .jsonl), `Guide.cs` (prompts do orquestrador e dos trabalhadores), `MainWindow.xaml(.cs)`, `Config.cs` (`%APPDATA%\CylCodeHub`).
- Publicar: `& "C:\Program Files\dotnet\dotnet.exe" publish src\CylCodeHub -c Release -o publish-next`, depois trocar em `publish` (com o Hub aberto: renomeie `CylCodeHub.exe`/`.dll` para `.antigo` e copie os novos).
- Testar sem mexer na tela: `CylCodeHub.exe --autoteste <pasta> <saida>` (com `CYLHUB_TESTE_ORQ=1`, orquestrador → trabalhador em haiku; gera prints, `relatorio.txt` e `status.json`).
- Segundo plano (0.2.4): `CloseAction` no config ("perguntar" | "minimizar" | "fechar"), bandeja em `TrayIcon.cs` (WinForms só para o NotifyIcon). Teste: `CYLHUB_TESTE_MODO=bandeja`.
- Anexos (0.2.5): `Attachments.cs`. Ctrl+V / Shift+Insert no terminal são pegos no `ComponentDispatcher.ThreadPreprocessMessage` (o terminal é um HWND nativo, o PreviewKeyDown do WPF não vê). Print vira PNG em `%APPDATA%\CylCodeHub\anexos` (apaga os com mais de 7 dias), arquivos copiados viram caminhos entre aspas, texto cola com as quebras como `\n` (o ConPTY do Windows 10 descarta o bracketed paste, e um `\r` enviaria a mensagem). Arrastar arquivos: `WM_DROPFILES` na janela do terminal. Botão de clipe no cabeçalho do bloco. Teste: `CYLHUB_TESTE_MODO=anexo` (aperta Ctrl+V de verdade e mexe no clipboard).
- `run\status.json` é lido pelo Cyl Win (monitor no botão do Claude Code e widget fixado). Mudou o formato aqui, mude `HubStatus.cs` no Cyl Win.
- Commits em `master`, mensagem em português. Ainda sem remoto: push só depois de o Marcelo aprovar criar o repositório.
