# Cyl Win (o app)

Versão atual: **0.4**

O programa que desenha a interface do Cyl Win por cima do Windows 10. Feito do zero em C# (.NET 8 + WPF), sem depender de apps de terceiros.

## O que a versão 0.4 faz

- **Barra de vidro no topo**, centralizada, que fica escondida e desce quando o mouse encosta na borda de cima.
- **Botão "Cyl"**: passando o mouse abre o modal do PC com CPU, temperatura, GPU, RAM, discos C: e D: (espaço livre e barra de ocupação) e tempo ligado. Clicando abre o Gerenciador de Tarefas.
- **Miniplayer do Spotify**, ao lado de "Cyl": capa, música · artista e os botões anterior, tocar/pausar e próxima. Só aparece com o Spotify aberto. Clicando na música abre o Spotify. Usa os controles de mídia do próprio Windows, por eventos (não fica consultando).
- **Volume**: passando o mouse no ícone de som abre o volume geral (0 a 100%, com botão de mudo). A rodinha do mouse em cima do ícone também muda o volume. O ícone mostra o nível e o mudo.
- **Mixer**: clicando no ícone de som abre o mixer próprio, com o volume geral e uma linha por app que tem som (ícone, nome, mudo e volume). Não abre mais o mixer do Windows.
- **Calendário**: clicando na data/hora abre a hora com segundos, a data por extenso e o mês (segunda a domingo, hoje em destaque, setas e "Hoje"). Clicando num dia, os eventos dele aparecem embaixo.
- **Google Agenda (só leitura)**: com o link iCal configurado, os dias com evento ganham um pontinho, aparecem os eventos do dia e os próximos (hoje e amanhã). 10 minutos antes de um evento a hora da barra fica âmbar. A agenda é baixada a cada 15 min e fica guardada para funcionar sem internet.
- **Notificações**: clicando no sino abre a lista das notificações da Central de Ações (ícone, app, título e há quanto tempo). Clicando numa, ela abre o texto completo com **Abrir** (abre o app) e **Dispensar**. Tem **Limpar** e o atalho para as configurações de notificação. O sino mostra quantas há.
- **Alfinete** na direita: fixa a barra (não esconde). Fica lembrado entre aberturas. Também está no botão direito da barra, junto com **Sair**.

### Como ligar o Google Agenda

1. Abra o Google Agenda no navegador e vá em **Configurações** (engrenagem).
2. Na esquerda, em "Configurações das minhas agendas", clique na sua agenda.
3. Desça até **Integrar agenda** e copie o **Endereço secreto no formato iCal** (termina em `basic.ics`).
4. No calendário do Cyl Win clique em **Configurar** (abre o `%APPDATA%\CylWin\config.json`) e cole o link entre as aspas:
   ```json
   { "pinned": false, "googleIcsUrls": ["https://calendar.google.com/calendar/ical/.../basic.ics"] }
   ```
5. Salve e clique em **Atualizar**. Dá para colocar mais de uma agenda na lista.

O endereço secreto dá acesso de leitura à sua agenda para quem tiver ele: não compartilhe. Criar ou editar eventos pelo Cyl Win precisaria de login com o Google (OAuth); fica para outra etapa.

## Leve de propósito

- Os números do PC só são medidos enquanto o modal está aberto, e as peças do modal, do volume e do mixer só são criadas na primeira vez que você usa.
- CPU e RAM vêm direto do kernel do Windows; GPU e temperatura vêm do driver de vídeo da AMD. Saíram o WMI e os contadores de desempenho do Windows, que pesavam bem mais.
- O coletor de memória do .NET está no modo simples (sem servidor, sem coleta em segundo plano).
- Depois que um popup fecha ou a barra se esconde, o Cyl Win devolve ao Windows a memória que não está usando (no máximo a cada 30 s).

Na 0.2 o app usava cerca de 140 MB de working set e 75 MB de memória privada. Na 0.3, em repouso, cerca de 32 MB e 43 MB.

## Limitações conhecidas

- **Temperatura e GPU**: o Windows não entrega a temperatura do Ryzen sem driver próprio. Como o Ryzen 5600GT é uma APU (CPU e GPU no mesmo chip), o Cyl Win lê a temperatura da CPU e o uso da GPU pelo driver de vídeo da AMD que já vem instalado (`atiadlxx.dll`, a biblioteca ADL). Não precisa de driver extra nem de administrador. Em PCs sem AMD o modal mostra "—" na temperatura e 0% na GPU.
- **CPU**: o número vem do tempo de uso dos núcleos. Pode ficar alguns pontos abaixo do Gerenciador de Tarefas, que também conta o turbo do processador.
- O mixer mostra os apps da saída de som padrão.
- Por enquanto só no monitor principal.
- Precisa do Windows 10 versão 1809 ou mais nova (por causa dos controles de mídia).

## Tirar da barra do Windows o que o Cyl Win já faz

O script `scripts\10-remover-substituidos.ps1` esconde na barra de tarefas do Windows: Notícias e interesses, pesquisa, Visão de Tarefas, Cortana, Pessoas, Reunir agora e, na bandeja, relógio, volume e rede. Mexe só no seu usuário (sem administrador), salva backup em `Documentos\CylWin\` e é desfeito com `scripts\10-reverter.ps1`.

## Como rodar

### Opção 1: pelo Claude Code (ou terminal), no seu PC

Precisa do **.NET 8 SDK** (gratuito):

```powershell
winget install Microsoft.DotNet.SDK.8
cd caminho\do\Cyl-Win
dotnet run --project src\CylWin
```

Para gerar o `.exe` em `publish\`:

```powershell
dotnet publish src\CylWin\CylWin.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

### Opção 2: baixar o .exe pronto

Cada push compila o app no GitHub Actions. Em **Actions → Build Cyl Win → último run → Artifacts → CylWin**, baixe e rode `CylWin.exe`. Precisa do **.NET 8 Desktop Runtime** (`winget install Microsoft.DotNet.DesktopRuntime.8`).

### Iniciar junto com o Windows

Crie um atalho para o `CylWin.exe` em `shell:startup` (Win+R → `shell:startup`).

## Arquivos

| Arquivo | O que faz |
|---|---|
| `TopBar.xaml` / `.cs` | A barra, o miniplayer, os popups (PC, volume, mixer) e a lógica de esconder/mostrar |
| `SystemStats.cs` | Lê CPU, GPU, RAM, discos e temperatura |
| `AmdSensors.cs` | Temperatura da CPU e uso da GPU pelo driver de vídeo da AMD (ADL) |
| `AudioCore.cs` | Volume geral e por app pelo Core Audio do Windows |
| `TopBar.Extras.cs` | Popups do calendário/agenda e das notificações |
| `Agenda.cs` | Baixa e lê a agenda .ics (Google Agenda), com repetições e cache |
| `WinNotifications.cs` | Lê, abre e dispensa as notificações da Central de Ações |
| `Config.cs` | Preferências em `%APPDATA%\CylWin\config.json` |
| `SpotifyMedia.cs` | Música, capa e controles do Spotify pelos controles de mídia do Windows |
| `Native.cs` | Chamadas Win32: vidro, cantos arredondados, mouse, memória, ícones |
| `App.xaml` | Cores e estilos do Cyl Win (inclui o slider de volume) |
