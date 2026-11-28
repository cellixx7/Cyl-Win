# Faz o Cyl Win abrir sozinho quando você entra no Windows.
# Cria a Tarefa Agendada "Cyl Win": no logon do usuário atual, sem atraso, prioridade alta,
# rodando como você (sem ser administrador), sem limite de tempo e sem parar na bateria.
# Precisa de administrador: se não for, pede a permissão (UAC) e se abre de novo.
# Para desfazer: scripts\remover-inicio.ps1
# Backup e registro do que foi feito: %APPDATA%\CylWin\inicio\
param(
    [string]$Usuario = "$env:USERDOMAIN\$env:USERNAME",
    [string]$Pasta = (Join-Path $env:APPDATA 'CylWin\inicio')
)

$ErrorActionPreference = 'Stop'
$NomeTarefa = 'Cyl Win'
$Exe = 'D:\Projetos\Cyl-Win\publish\CylWin.exe'

# --- administrador? se não, abre de novo pedindo permissão (com o mesmo usuário e pasta) ---
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host 'Pedindo permissão de administrador para criar a tarefa...'
    $argumentos = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Usuario `"$Usuario`" -Pasta `"$Pasta`""
    try { Start-Process powershell.exe -Verb RunAs -ArgumentList $argumentos }
    catch { Write-Host 'Sem a permissão de administrador, nada foi feito.' }
    exit
}

New-Item -ItemType Directory -Force -Path $Pasta | Out-Null
$carimbo = Get-Date -Format 'yyyyMMdd-HHmmss'
$log = Join-Path $Pasta 'inicio.log'
function Registrar([string]$texto) {
    $linha = "$(Get-Date -Format 's')  $texto"
    Add-Content -Path $log -Value $linha -Encoding UTF8
    Write-Host $texto
}

try {
    Registrar "instalar-inicio: usuário $Usuario, programa $Exe"
    if (-not (Test-Path $Exe)) { Registrar "AVISO: $Exe não existe ainda; a tarefa é criada mesmo assim." }

    # backup da tarefa antiga, se já existir
    $antiga = Get-ScheduledTask -TaskName $NomeTarefa -ErrorAction SilentlyContinue
    if ($antiga) {
        $backup = Join-Path $Pasta "tarefa-antiga-$carimbo.xml"
        Export-ScheduledTask -TaskName $NomeTarefa -TaskPath $antiga.TaskPath | Out-File -FilePath $backup -Encoding UTF8
        Registrar "Já existia uma tarefa '$NomeTarefa': cópia em $backup"
    }

    $acao = New-ScheduledTaskAction -Execute $Exe -WorkingDirectory (Split-Path $Exe)
    $gatilho = New-ScheduledTaskTrigger -AtLogOn -User $Usuario     # sem atraso (Delay vazio)
    $quem = New-ScheduledTaskPrincipal -UserId $Usuario -LogonType Interactive -RunLevel Limited  # como você, sem elevar
    $ajustes = New-ScheduledTaskSettingsSet `
        -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit ([TimeSpan]::Zero) `
        -Priority 1 `
        -MultipleInstances IgnoreNew `
        -StartWhenAvailable `
        -Compatibility Win8
    # prioridade 1 = alta (0 seria tempo real, que não se usa; o padrão do Windows é 7, abaixo do normal)
    $ajustes.DisallowStartIfOnBatteries = $false
    $ajustes.StopIfGoingOnBatteries = $false
    $ajustes.IdleSettings.StopOnIdleEnd = $false

    $tarefa = New-ScheduledTask -Action $acao -Trigger $gatilho -Principal $quem -Settings $ajustes `
        -Description 'Abre o Cyl Win (barra no topo e dock) quando você entra no Windows. Criada por scripts\instalar-inicio.ps1; para tirar, use scripts\remover-inicio.ps1.'
    Register-ScheduledTask -TaskName $NomeTarefa -InputObject $tarefa -Force | Out-Null

    $nova = Join-Path $Pasta "tarefa-instalada-$carimbo.xml"
    Export-ScheduledTask -TaskName $NomeTarefa | Out-File -FilePath $nova -Encoding UTF8
    Registrar "Tarefa '$NomeTarefa' criada. Cópia do que foi gravado: $nova"
    Registrar 'Pronto: o Cyl Win abre sozinho no próximo logon.'
}
catch {
    Registrar "ERRO: $($_.Exception.Message)"
}

Write-Host ''
Read-Host 'Aperte Enter para fechar'
