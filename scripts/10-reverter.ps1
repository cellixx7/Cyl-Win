<#
.SYNOPSIS
  Desfaz o 10-remover-substituidos.ps1: devolve a barra de tarefas do Windows como estava.

.DESCRIPTION
  Lê o backup mais recente (Documentos\CylWin\backup-*.json), ou o que você passar em -Backup,
  e põe cada valor de volta. O que não existia antes é apagado. Depois reinicia o Explorer.

.EXAMPLE
  .\scripts\10-reverter.ps1
  .\scripts\10-reverter.ps1 -Backup "$HOME\Documents\CylWin\backup-2026-11-26_03-30-00.json"
#>
param(
    [string]$Backup
)

$ErrorActionPreference = 'Stop'

if (-not $Backup) {
    $pasta = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'CylWin'
    $Backup = Get-ChildItem $pasta -Filter 'backup-*.json' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Backup -or -not (Test-Path $Backup)) {
    throw "Não achei o backup. Passe o caminho com -Backup."
}

Write-Host "Restaurando de $Backup"
$itens = Get-Content $Backup -Raw -Encoding UTF8 | ConvertFrom-Json

foreach ($i in $itens) {
    try {
        if ($i.Existia) {
            if (-not (Test-Path $i.Path)) { New-Item -Path $i.Path -Force | Out-Null }
            New-ItemProperty -Path $i.Path -Name $i.Name -Value $i.Valor -PropertyType DWord -Force | Out-Null
        }
        elseif (Test-Path $i.Path) {
            Remove-ItemProperty -Path $i.Path -Name $i.Name -ErrorAction SilentlyContinue
        }
        Write-Host "  [ok] $($i.Desc)"
    }
    catch {
        Write-Host "  [falhou] $($i.Desc): $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

Write-Host "Reiniciando o Explorer..."
Stop-Process -Name explorer -Force
Start-Sleep -Seconds 2
if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe }
Write-Host "Pronto: a barra do Windows voltou como era."
