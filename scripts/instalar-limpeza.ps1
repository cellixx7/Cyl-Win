<#
  Instala a tarefa "Cyl Win Limpeza": deixa o botão Limpeza do Cyl Win limpar as pastas do
  Windows (Temp do Windows, Windows Update, Prefetch, relatórios de erro do sistema) sem
  aparecer a janela de permissão (UAC) a cada vez.

  Como usar: clique com o botão direito neste arquivo > "Executar com o PowerShell" (ele pede
  administrador uma vez) ou, num PowerShell:
      powershell -ExecutionPolicy Bypass -File scripts\instalar-limpeza.ps1

  O que faz:
    1. copia o CylWin.exe de ..\publish para "C:\Program Files\CylWin Limpeza" (pasta que só o
       administrador altera: assim nenhum programa comum consegue trocar o .exe que roda elevado);
    2. registra a Tarefa Agendada "Cyl Win Limpeza", com "executar com privilégios mais altos",
       sem gatilho (só roda quando o Cyl Win pede), para o seu usuário, só com você conectado;
    3. a tarefa roda: CylWin.exe --limpeza "%LOCALAPPDATA%\CylWin\limpeza\pedido.json".
       O processo elevado só aceita a lista fixa de pastas do próprio app (nada de caminho vindo
       do arquivo).

  Depois de atualizar o Cyl Win, rode de novo para a cópia elevada acompanhar (não é obrigatório:
  a cópia antiga continua funcionando enquanto o formato do pedido não mudar).
  Para desfazer: scripts\remover-limpeza.ps1
#>
param(
    [string]$Exe = (Join-Path (Split-Path $PSScriptRoot -Parent) 'publish\CylWin.exe')
)

$ErrorActionPreference = 'Stop'
$taskName = 'Cyl Win Limpeza'
$destDir = Join-Path $env:ProgramFiles 'CylWin Limpeza'
$destExe = Join-Path $destDir 'CylWin.exe'

# precisa de administrador: se não tiver, abre a si mesmo pedindo (uma vez)
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host 'Pedindo permissão de administrador...'
    Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Exe', "`"$Exe`"")
    return
}

if (-not (Test-Path -LiteralPath $Exe)) {
    Write-Host "Não achei o Cyl Win em: $Exe" -ForegroundColor Red
    Write-Host 'Passe o caminho certo: -Exe "D:\...\CylWin.exe"'
    Read-Host 'Enter para fechar' | Out-Null
    return
}

# 1. a cópia protegida
New-Item -ItemType Directory -Force -Path $destDir | Out-Null
Copy-Item -LiteralPath $Exe -Destination $destExe -Force
Write-Host "Copiado para $destExe"

# a pasta onde o app e o processo elevado conversam
$talk = Join-Path $env:LOCALAPPDATA 'CylWin\limpeza'
New-Item -ItemType Directory -Force -Path $talk | Out-Null
$request = Join-Path $talk 'pedido.json'

# 2. a tarefa (sem gatilho; o Cyl Win dispara com "schtasks /run")
$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute $destExe -Argument "--limpeza `"$request`"" -WorkingDirectory $destDir
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
    -ExecutionTimeLimit (New-TimeSpan -Minutes 30) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Settings $settings `
    -Description 'Limpeza de arquivos temporários do Cyl Win (pastas do Windows). Só roda quando o Cyl Win pede.' -Force | Out-Null

Write-Host "Tarefa '$taskName' instalada para $user." -ForegroundColor Green
Write-Host 'Pronto: o botão Limpeza do Cyl Win não vai mais pedir permissão.'
Read-Host 'Enter para fechar' | Out-Null
