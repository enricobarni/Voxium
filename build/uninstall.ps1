<#
.SYNOPSIS
  Remove a instalação por usuário do Voxium e seus atalhos. Configurações (%APPDATA%\Voxium) e gravações
  (Músicas\Voxium) são mantidas, a menos que -RemoveSettings seja usado. Vozes importadas ficam em
  models\voices dentro da instalação: sem -Force, a desinstalação para e lista essas vozes para você copiá-las antes.
#>
param([string]$Destination = (Join-Path $env:LOCALAPPDATA "Programs\Voxium"), [switch]$RemoveSettings, [switch]$Force)
$ErrorActionPreference = "Stop"
if (Get-Process Voxium -ErrorAction SilentlyContinue) { throw "Feche o Voxium antes de desinstalar." }
if (-not (Test-Path (Join-Path $Destination "Voxium.exe"))) { throw "Voxium não encontrado em $Destination" }
$imported = Get-ChildItem (Join-Path $Destination "models\voices") -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne "voxium-base" }
if ($imported -and -not $Force) {
    Write-Host "Vozes importadas que seriam apagadas:" -ForegroundColor Yellow
    $imported | ForEach-Object { Write-Host "  $($_.FullName)" }
    throw "Copie essas pastas para outro lugar e rode de novo com -Force para desinstalar."
}
$exe = (Resolve-Path (Join-Path $Destination "Voxium.exe")).Path
$shell = New-Object -ComObject WScript.Shell
foreach ($l in @((Join-Path ([Environment]::GetFolderPath("Programs")) "Voxium.lnk"), (Join-Path ([Environment]::GetFolderPath("Desktop")) "Voxium.lnk"))) {
    # só remove atalhos que apontam para esta instalação
    if ((Test-Path $l) -and ($shell.CreateShortcut($l).TargetPath -eq $exe)) { Remove-Item $l }
}
Remove-Item $Destination -Recurse -Force
if ($RemoveSettings) { Remove-Item (Join-Path $env:APPDATA "Voxium") -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "Voxium removido."
