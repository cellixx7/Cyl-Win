# Cyl Win (o app)

Versão atual: **0.9**

O programa que desenha a interface do Cyl Win por cima do Windows 10. Feito do zero em C# (.NET 8 + WPF), sem depender de apps de terceiros.

## O que a versão 0.10 faz

- **Barra de vidro no topo**, centralizada, que fica escondida e desce quando o mouse fica 0,3 s na borda de cima.
- **Botão "Cyl"**: com o mouse parado em cima por 0,3 s abre o modal do PC com CPU, temperatura, GPU, RAM, discos C: e D: (espaço livre e barra de ocupação) e tempo ligado. Clicando abre o Gerenciador de Tarefas.
- **Miniplayer do Spotify**, ao lado de "Cyl": capa, música · artista e os botões anterior, tocar/pausar e próxima. Só aparece com o Spotify aberto. Clicando na música abre o Spotify. Usa os controles de mídia do próprio Windows, por eventos (não fica consultando).
- **Volume**: com o mouse parado no ícone de som por 0,3 s abre o volume geral (0 a 100%, com botão de mudo). A rodinha do mouse em cima do ícone também muda o volume. O ícone mostra o nível e o mudo.
- **Mixer**: clicando no ícone de som abre o mixer próprio, com o volume geral e uma linha por app que tem som (ícone, nome, mudo e volume). Não abre mais o mixer do Windows.
- **Calendário**: clicando na data/hora abre a hora com segundos, a data por extenso e o mês (segunda a domingo, hoje em destaque, setas e "Hoje"). Clicando num dia, os eventos dele aparecem embaixo.
- **Google Agenda com login**: "Entrar com Google" no calendário. Depois disso os dias com evento ganham um pontinho na cor da agenda, aparecem os eventos do dia e os próximos (hoje e amanhã), e 10 minutos antes de um evento a hora da barra fica âmbar. Sincroniza a cada 5 min e quando a internet volta; sem internet usa a última cópia e mostra "offline · atualizado às HH:mm". Por enquanto só lê; a permissão de criar eventos já é pedida no login para a próxima etapa.
- **Notificações**: clicando no sino abre a lista das notificações da Central de Ações (ícone, app, título e há quanto tempo). Clicando numa, ela abre o texto completo com **Abrir** (abre o app) e **Dispensar**. Tem **Limpar** e o atalho para as configurações de notificação. O sino mostra quantas há.
- **Bandeja**: a setinha à esquerda do som abre a gaveta com os ícones da bandeja do Windows (os visíveis e os ocultos), com os cliques esquerdo, duplo e direito indo para o app como na bandeja original (o menu do Discord, por exemplo). **Arraste** um ícone da gaveta para a barra para fixá-lo ali; arraste da barra para fora (ou de volta para a gaveta) para tirar. Os fixados ficam em `trayPinned` no config.json e se atualizam sozinhos (a cada 10 s) quando o app troca o ícone.
- **Espera do hover**: os popups que abrem ao passar o mouse só abrem depois de o mouse ficar parado 0,3 s em cima do ícone; a borda do item acende num fade suave durante a espera, sem fundo claro. Clique abre na hora. Ajuste em `hoverDelayMs` no config.json (0 = na hora).
- **Brilho antes de descer**: encostando o mouse no topo, um brilho ciano suave acende com um reflexo de luz passando, em 0,3 s; completando, a barra desce. Depois o brilho fica aceso, mais suave, atrás da barra enquanto ela estiver à vista, e some junto com ela. Tirou o mouse antes: o brilho apaga e nada acontece. Ajuste em `revealDelayMs` no config.json (padrão 300; 0 = desce na hora). Abrir o .exe de novo mostra a barra na hora.
- **Tela cheia**: com um jogo ou vídeo em tela cheia na frente (exclusivo ou janela sem borda cobrindo o monitor), a barra some e não desce, mesmo fixada. Saindo da tela cheia, volta ao normal.
- **Agenda por link e por conta**: dá para usar os links iCal (nunca expiram) e o login do Google juntos. Com login, as agendas da conta aparecem com caixinha para escolher; a que já vem por link não é baixada de novo. Se o login vencer, os eventos ficam com a última cópia, a hora fica âmbar e aparece **Entrar de novo**.
- **Troca de versão sozinha**: `scripts\build-and-update.ps1` compila para `publish-next` e grava `update.ready` no fim. O Cyl Win aberto vê isso em até 2 s, mostra "Atualizando Cyl Win…", se fecha, copia a versão nova por cima e abre de novo com "Atualizado para x.y.z". No botão direito da barra também tem **Reiniciar Cyl Win**.
- **Ícone de rede**: escondido por padrão (`showNetworkIcon` no config.json liga de novo).
- **Modal do Spotify**: com o mouse parado na música do miniplayer abre a capa grande, música, artista, álbum e anterior, tocar/pausar e próxima. A **barra de progresso** (com os tempos) fica no próprio miniplayer quando a largura da barra deixa espaço; clique ou arraste para pular.
- **Largura da barra**: arraste a borda esquerda ou direita para esticar ou encolher; ela cresce igual para os dois lados, de 300 px até a tela toda. Estreita, ficam sempre o Cyl, a setinha da bandeja e data + hora; o resto sai por etapas (progresso, botões do player, ícones fixados — que voltam para a gaveta —, alfinete, o texto da música encolhe como "Master… | Metall…", notificações, volume). Fica lembrada (`barWidth` no config.json); botão direito › **Redefinir largura da barra** volta ao padrão.
- **Alfinete** na direita: fixa a barra (não esconde). Fica lembrado entre aberturas. Também está no botão direito da barra, junto com **Sair**.
- **Clima**: uma caixinha de vidro à parte, colada à direita da barra, com o ícone do tempo e a temperatura (padrão: Brasília-DF). Desce e sobe com a barra, com o mesmo brilho, acompanha a largura e some em tela cheia. Com o mouse parado 0,3 s em cima abre o lugar, a condição, sensação térmica, umidade, chance de chuva, vento, mín/máx do dia, as próximas 6 horas e os próximos 5 dias. Dados do Open-Meteo (sem chave), a cada 15 min e quando a internet volta; a última resposta fica em `weather-cache.json` para funcionar offline. O lugar muda em `weatherPlace`, `weatherLat` e `weatherLon` no config.json.
- **Menu do botão direito** (vidro, com ícones; fecha como o da barra de tarefas: clique fora, Esc, tecla Win ou outra janela na frente): Gerenciador de Tarefas, Mostrar área de trabalho, Explorador de Arquivos, Configurações do Windows, Painel de Controle, Terminal (Windows Terminal ou PowerShell); Bloquear PC e **Energia** › Suspender, Reiniciar e Desligar (os dois últimos pedem confirmação num mini diálogo do próprio app); e as opções do Cyl Win.
- **App Claude**: o ícone do Claude ao lado do "Cyl" traz o app para a frente (restaura se estiver minimizado) ou abre, se estiver fechado.
- **Claude Code**: o ícone de terminal ao lado abre (no clique) um painel com as pastas de `D:\Projetos` (muda em `claudeCodeRoot` no config.json), da mais mexida para a menos, com **estrela** para favoritar (favoritas no topo), **Recentes** (abertas pelo painel, completadas com o histórico do Claude Code) e **busca** digitando (setas e Enter funcionam). Antes de abrir dá para escolher **Conversa** (Nova, Continuar a última `--continue`, Retomar `--resume`), **Modelo** (Padrão, Opus, Sonnet, Haiku) e **Permissão** (Normal, Aceitar edições, Plano); as escolhas ficam lembradas. **Abrir** ou duplo clique abre o Claude Code no Windows Terminal (ou PowerShell, se não houver) na pasta, com o título "Claude · pasta". **Escolher outra pasta…** abre o seletor do Windows. Embaixo, **Sessões abertas** lista os Claude Code rodando em terminais, com a pasta de cada um; clicar traz a janela para a frente. O painel fecha ao clicar fora, com Esc ou quando outra janela vem para a frente.
- **Dock (0.10)**: a barra de tarefas do Windows some e uma dock de vidro, igual à de cima, toma o lugar embaixo, no centro. **Iniciar** na ponta esquerda (abre o menu Iniciar; a tecla Win continua funcionando) e os apps no centro: primeiro os **fixados** (na primeira vez vêm os fixados da barra do Windows; ficam em `dockPinned` no config.json), depois os abertos, agrupados por app. O tracinho ciano embaixo mostra o que está aberto (mais longo e forte no app da frente). **Clique** abre, traz para a frente ou minimiza (com várias janelas, alterna entre elas); **botão do meio** abre uma janela nova; **botão direito** mostra as janelas, Abrir nova janela, Fixar/Desafixar e Fechar janela(s); **mouse parado** 0,3 s mostra a prévia ao vivo das janelas (clique vai para a janela, o X fecha); **arrastar** um fixado muda a ordem. Ela aparece encostando o mouse na borda de baixo (o brilho carrega em 0,3 s) e **a barra de cima desce junto**; as duas somem quando o mouse sai das duas. Some em tela cheia. Com o alfinete, as duas ficam fixas (as janelas maximizadas param acima da dock). A largura segue o conteúdo, ou estique pelas bordas (Redefinir largura da dock no menu). **Esconder a barra do Windows** no menu (ou `"hideWindowsTaskbar": false`) devolve a barra do Windows.
  - **Emergência**: a barra do Windows volta sozinha quando o Cyl Win fecha (normal, atualização ou erro) e um vigia devolve se ele for finalizado à força. Se mesmo assim ela sumir: clique com o botão direito em `scripts\restaurar-barra-windows.ps1` (ou na cópia em `%APPDATA%\CylWin`) › Executar com o PowerShell — ou reinicie o Windows Explorer no Gerenciador de Tarefas.
- **Memória**: 1 min depois de abrir, o Cyl Win devolve ao Windows a memória da inicialização e grava um retrato em `%APPDATA%\CylWin\memoria.txt` (working set, private bytes, heap do .NET). A caixinha do clima desliga com `"weather": false` no config.json.

## Ligar o Google Agenda

O login é o do próprio Google, no navegador. Só que o Google exige que todo app que pede acesso à agenda tenha um "ID do cliente". Como o Cyl Win é seu, você cria esse ID uma vez, de graça, na sua conta:

1. Entre em <https://console.cloud.google.com/> com a sua conta e crie um projeto (ex.: **Cyl Win**).
2. Em **APIs e serviços › Biblioteca**, procure **Google Calendar API** e clique em **Ativar**.
3. Em **Google Auth Platform** (ou **Tela de consentimento OAuth**), clique em **Começar**: nome do app **Cyl Win**, seu e-mail de suporte, público **Externo**, seu e-mail de contato. Salve.
4. Em **Público**, adicione o seu e-mail em **Usuários de teste**. Depois clique em **Publicar app** para ficar **Em produção**. Isso importa: em "Teste" o Google derruba o login a cada 7 dias. Não precisa enviar para verificação; é um app só seu.
5. Em **Clientes**, clique em **Criar cliente**, tipo **App para computador**, nome **Cyl Win**, e **Criar**. Clique em **Baixar JSON**.
6. Salve esse arquivo como `%APPDATA%\CylWin\google-client.json` (no calendário do Cyl Win, **Abrir pasta** abre essa pasta). O Cyl Win lê o JSON do jeito que o Google entrega.
7. No calendário do Cyl Win, clique em **Entrar com Google**. O navegador abre, você escolhe a conta e aceita. Como o app não é verificado, o Google mostra um aviso: clique em **Avançado › Acessar Cyl Win**.

Pronto: aparece o seu e-mail no rodapé do calendário. **Sair da conta** desconecta e apaga a cópia local.

Onde ficam as coisas: a chave de acesso fica em `%APPDATA%\CylWin\google-token.bin`, protegida pelo Windows (só o seu usuário, neste PC, consegue abrir). O `google-client.json` e o token nunca vão para o repositório (estão no `.gitignore`).

Alternativa sem login: o "Endereço secreto no formato iCal" de uma agenda (Google Agenda › Configurações › a agenda › Integrar agenda) pode ser colado em `googleIcsUrls` no `%APPDATA%\CylWin\config.json`. É só leitura.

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
| `Agenda.cs` | Junta os eventos (Google ou .ics), sincroniza e guarda a cópia offline |
| `GoogleCalendar.cs` | Login com o Google (OAuth com PKCE) e leitura dos eventos pela API |
| `WinNotifications.cs` | Lê, abre e dispensa as notificações da Central de Ações |
| `Config.cs` | Preferências em `%APPDATA%\CylWin\config.json` |
| `SpotifyMedia.cs` | Música, capa e controles do Spotify pelos controles de mídia do Windows |
| `Native.cs` | Chamadas Win32: vidro, cantos arredondados, mouse, memória, ícones |
| `App.xaml` | Cores e estilos do Cyl Win (inclui o slider de volume) |
