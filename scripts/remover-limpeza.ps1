<#
  Desfaz o scripts\instalar-limpeza.ps1: apaga a Tarefa Agendada "Cyl Win Limpeza" e a cópia do
  CylWin.exe em "C:\Program Files\CylWin Limpeza". O botão Limpeza continua funcionando, mas as
  pastas do Windows voltam a pedir permissão de administrador.

  Como usar: botão direito > "Executar com o PowerShell" (pede administrador uma vez) ou
      powershell -ExecutionPolicy Bypass -File scripts\remover-limpeza.ps1
#>
$ErrorActionPreference = 'Stop'
$taskName = 'Cyl Win Limpeza'
$destDir = Join-Path $env:ProgramFiles 'CylWin Limpeza'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host 'Pedindo permissão de administrador...'
    Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    return
}

if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
    Write-Host "Tarefa '$taskName' removida."
} else {
    Write-Host "A tarefa '$taskName' não estava instalada."
}

if (Test-Path -LiteralPath $destDir) {
    Remove-Item -LiteralPath $destDir -Recurse -Force
    Write-Host "Pasta $destDir apagada."
}

Write-Host 'Pronto.' -ForegroundColor Green
Read-Host 'Enter para fechar' | Out-Null
