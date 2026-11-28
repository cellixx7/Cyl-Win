# Prompt inicial (colar no orquestrador do Cyl Code Hub ou no Claude Code CLI)

Você vai continuar o Cyl Win. Primeiro leia `D:\Projetos\Cyl-Win\CLAUDE.md` inteiro: ali estão o contexto, as regras e as decisões. Depois faça estas tarefas, nesta ordem:

1. **Fontes.** O Marcelo autoriza baixar.
   - Baixe **Space Grotesk** (texto da interface) e **JetBrains Mono** (números e horas) só das fontes oficiais, ambas com licença OFL: o repositório do Google Fonts (`github.com/google/fonts`, pasta `ofl/`) ou o GitHub oficial de cada fonte.
   - Salve cada download numa pasta nova e vazia. Copie só os `.ttf` que forem usados para `src\CylWin\Theme\Fonts\`. Space Grotesk: Regular, Medium, SemiBold e Bold (ou a variável). JetBrains Mono: Regular e SemiBold.
   - Ponha junto o `OFL.txt` de cada fonte.
   - Embuta como `Resource` no csproj e aponte `Font.Ui` e `Font.Mono` em `Theme\Tokens.xaml` com a sintaxe `pack://application:,,,/Theme/Fonts/#Nome da Família`. Ajuste `Theme.UiFont` e `Theme.MonoFont` se precisar.
   - Confira se a barra continua cabendo: o `TopBar.Fit.cs` mede tudo e a Space Grotesk é mais larga que a Segoe UI.
   - Suba a versão para **1.2.0**, rode `scripts\build-and-update.ps1`, confira a troca (PID novo e vigia) e faça um commit.

2. **Push.** O Marcelo autoriza.
   - **Cyl Win:** `git push origin claude/project-thread-4izaqq` em `D:\Projetos\Cyl-Win`. Se for rejeitado, faça `git fetch` e `git merge`; nunca force.
   - **Cyl Code Hub** (`D:\Projetos\Cyl-Code-Hub`): ainda não tem remoto. Pergunte ao Marcelo se ele quer criar o repositório `cellixx7/Cyl-Code-Hub` (privado) com `gh repo create`. Só depois do sim, adicione o remoto e dê push no `main`.
   - Nunca suba `publish\`, `publish-next\` nem arquivos de credencial (já estão no `.gitignore`).

3. **Relate** em poucas linhas: o que mudou, os hashes dos commits, o que não deu para testar na tela real, e por qual item da lista "O que falta" do CLAUDE.md seguir. Sugira um e espere o Marcelo escolher.
