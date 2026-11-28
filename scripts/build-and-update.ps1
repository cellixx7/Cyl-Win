<#
.SYNOPSIS
  Compila o Cyl Win e entrega a versão nova para o app que está aberto se trocar sozinho.

.DESCRIPTION
  Compila para ..\publish-next e, só no fim, grava publish-next\update.ready. O Cyl Win aberto
  (0.6.1 ou mais novo, rodando de ..\publish) vê o marcador em até 2 s, se fecha, copia a
  versão nova por cima e abre de novo, mostrando "Atualizado para x.y.z" na barra.
  Se o Cyl Win não estiver aberto, a troca acontece na próxima vez que ele abrir.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$next = Join-Path $root 'publish-next'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }

if (Test-Path $next) { Remove-Item $next -Recurse -Force }
& $dotnet publish (Join-Path $root 'src\CylWin\CylWin.csproj') -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -o $next
if ($LASTEXITCODE -ne 0) { throw "A compilação falhou; nada foi trocado." }

# autoteste: monta as telas sem mostrar nada; com erro de XAML/estilo, não troca a versão aberta
$test = Start-Process (Join-Path $next "CylWin.exe") -ArgumentList "--autoteste" -PassThru -Wait -WindowStyle Hidden
if ($test.ExitCode -ne 0) {
    $log = Join-Path $env:TEMP "cylwin-autoteste.txt"
    throw "O autoteste falhou; nada foi trocado. Detalhes: $log"
}

Set-Content -Path (Join-Path $next 'update.ready') -Value (Get-Date -Format o) -Encoding ascii
Write-Host "Versão nova pronta em $next. O Cyl Win aberto se troca sozinho em alguns segundos."
