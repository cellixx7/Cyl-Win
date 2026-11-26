<#
.SYNOPSIS
  Cyl Win, Fase 10: tira da barra de tarefas do Windows 10 o que a barra do Cyl Win já faz.

.DESCRIPTION
  Mexe só no registro do SEU usuário (HKCU), sem precisar de administrador.
  Antes de mudar qualquer coisa, salva os valores antigos em:
    Documentos\CylWin\backup-<data>.json  (usado pelo 10-reverter.ps1)
    Documentos\CylWin\backup-<data>.reg   (cópia de segurança no formato do Editor do Registro)
  No fim reinicia o Explorer para as mudanças aparecerem.

  O que muda:
    1. Notícias e interesses: desligado
    2. Caixa/ícone de pesquisa: escondido (Win+S e a tecla Windows continuam pesquisando)
    3. Botão Visão de Tarefas: escondido (Win+Tab continua funcionando)
    4. Botão Cortana: escondido
    5. Pessoas: escondido
    6. Reunir agora: escondido
    7. Relógio da bandeja: escondido (o Cyl Win mostra data e hora)
    8. Ícone de volume da bandeja: escondido (o Cyl Win tem volume e mixer)
    9. Ícone de rede da bandeja: escondido (o Cyl Win mostra a rede)

  Fica de fora, de propósito:
    - Central de ações: desligar ela também desliga as notificações que o sino do Cyl Win abre.
    - Qualquer coisa que exija administrador (HKLM) ou que não dê para desfazer.

.EXAMPLE
  .\scripts\10-remover-substituidos.ps1
  .\scripts\10-remover-substituidos.ps1 -SemReiniciarExplorer
#>
param(
    [switch]$SemReiniciarExplorer
)

$ErrorActionPreference = 'Stop'

$adv  = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
$pol  = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer'

# Caminho, nome, valor novo, descrição
$itens = @(
    @{ Path = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Feeds'; Name = 'ShellFeedsTaskbarViewMode'; Value = 2; Desc = 'Notícias e interesses' }
    @{ Path = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Search'; Name = 'SearchboxTaskbarMode'; Value = 0; Desc = 'Pesquisa na barra' }
    @{ Path = $adv; Name = 'ShowTaskViewButton'; Value = 0; Desc = 'Botão Visão de Tarefas' }
    @{ Path = $adv; Name = 'ShowCortanaButton';  Value = 0; Desc = 'Botão Cortana' }
    @{ Path = "$adv\People"; Name = 'PeopleBand'; Value = 0; Desc = 'Pessoas' }
    @{ Path = $pol; Name = 'HideSCAMeetNow'; Value = 1; Desc = 'Reunir agora' }
    @{ Path = $pol; Name = 'HideClock';      Value = 1; Desc = 'Relógio da bandeja' }
    @{ Path = $pol; Name = 'HideSCAVolume';  Value = 1; Desc = 'Ícone de volume da bandeja' }
    @{ Path = $pol; Name = 'HideSCANetwork'; Value = 1; Desc = 'Ícone de rede da bandeja' }
)

$pasta = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'CylWin'
New-Item -ItemType Directory -Force $pasta | Out-Null
$stamp = Get-Date -Format 'yyyy-MM-dd_HH-mm-ss'
$jsonBackup = Join-Path $pasta "backup-$stamp.json"
$regBackup  = Join-Path $pasta "backup-$stamp.reg"

# ---------- 1. backup ----------
$antigos = foreach ($i in $itens) {
    $valor = $null
    $existia = $false
    if (Test-Path $i.Path) {
        $p = Get-ItemProperty -Path $i.Path -Name $i.Name -ErrorAction SilentlyContinue
        if ($null -ne $p) { $valor = $p.($i.Name); $existia = $true }
    }
    [pscustomobject]@{ Path = $i.Path; Name = $i.Name; Existia = $existia; Valor = $valor; Desc = $i.Desc }
}
$antigos | ConvertTo-Json | Set-Content -Path $jsonBackup -Encoding UTF8

# cópia .reg das chaves envolvidas (as que existem)
$chaves = $itens.Path | Sort-Object -Unique | Where-Object { Test-Path $_ }
$tmp = New-Item -ItemType Directory -Force (Join-Path $env:TEMP "cylwin-reg-$stamp")
$n = 0
foreach ($c in $chaves) {
    $n++
    $arquivo = Join-Path $tmp "$n.reg"
    & reg.exe export ($c -replace '^HKCU:\\', 'HKCU\') $arquivo /y | Out-Null
}
Get-ChildItem $tmp -Filter *.reg | Get-Content | Set-Content -Path $regBackup -Encoding Unicode
Remove-Item $tmp -Recurse -Force

Write-Host "Backup salvo em:"
Write-Host "  $jsonBackup"
Write-Host "  $regBackup"
Write-Host ""

# ---------- 2. aplicar ----------
foreach ($i in $itens) {
    try {
        if (-not (Test-Path $i.Path)) { New-Item -Path $i.Path -Force | Out-Null }
        New-ItemProperty -Path $i.Path -Name $i.Name -Value $i.Value -PropertyType DWord -Force | Out-Null
        Write-Host "  [ok] $($i.Desc)"
    }
    catch {
        Write-Host "  [falhou] $($i.Desc): $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

# ---------- 3. reiniciar o Explorer ----------
if (-not $SemReiniciarExplorer) {
    Write-Host ""
    Write-Host "Reiniciando o Explorer (a barra de tarefas pisca e volta)..."
    Stop-Process -Name explorer -Force
    Start-Sleep -Seconds 2
    if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe }
}

Write-Host ""
Write-Host "Pronto. Para desfazer: .\scripts\10-reverter.ps1"
