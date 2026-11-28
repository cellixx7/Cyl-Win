# Desfaz o scripts\instalar-inicio.ps1: apaga a Tarefa Agendada "Cyl Win".
# O Cyl Win deixa de abrir sozinho no logon. Não fecha o Cyl Win que está aberto agora.
# Precisa de administrador: se não for, pede a permissão (UAC) e se abre de novo.
# Antes de apagar, guarda uma cópia da tarefa em %APPDATA%\CylWin\inicio\
param(
    [string]$Pasta = (Join-Path $env:APPDATA 'CylWin\inicio')
)

$ErrorActionPreference = 'Stop'
$NomeTarefa = 'Cyl Win'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host 'Pedindo permissão de administrador para apagar a tarefa...'
    $argumentos = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Pasta `"$Pasta`""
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
    $tarefa = Get-ScheduledTask -TaskName $NomeTarefa -ErrorAction SilentlyContinue
    if (-not $tarefa) {
        Registrar "remover-inicio: não há tarefa '$NomeTarefa'. Nada a fazer."
    }
    else {
        $backup = Join-Path $Pasta "tarefa-removida-$carimbo.xml"
        Export-ScheduledTask -TaskName $NomeTarefa -TaskPath $tarefa.TaskPath | Out-File -FilePath $backup -Encoding UTF8
        Unregister-ScheduledTask -TaskName $NomeTarefa -TaskPath $tarefa.TaskPath -Confirm:$false
        Registrar "remover-inicio: tarefa '$NomeTarefa' apagada. Cópia em $backup"
        Registrar 'O Cyl Win não abre mais sozinho no logon.'
    }
}
catch {
    Registrar "ERRO: $($_.Exception.Message)"
}

Write-Host ''
Read-Host 'Aperte Enter para fechar'
