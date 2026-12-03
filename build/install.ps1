<#
.SYNOPSIS
  Instala o Voxium para o usuário atual (sem administrador): copia para %LOCALAPPDATA%\Programs\Voxium
  e cria atalho no Menu Iniciar. Rode a partir da pasta extraída do ZIP.
#>
param([string]$Destination = (Join-Path $env:LOCALAPPDATA "Programs\Voxium"), [switch]$DesktopShortcut, [switch]$NoShortcut)
$ErrorActionPreference = "Stop"
$src = $PSScriptRoot
if (-not (Test-Path (Join-Path $src "Voxium.exe"))) { throw "Voxium.exe não encontrado em $src" }
if (Get-Process Voxium -ErrorAction SilentlyContinue) { throw "Feche o Voxium antes de instalar." }
New-Item -ItemType Directory -Force $Destination | Out-Null
if ((Resolve-Path $src).Path -ne (Resolve-Path $Destination).Path) {
    Copy-Item (Join-Path $src "*") $Destination -Recurse -Force
}
$shell = New-Object -ComObject WScript.Shell
$links = if ($NoShortcut) { @() } else { @(Join-Path ([Environment]::GetFolderPath("Programs")) "Voxium.lnk") }
if ($DesktopShortcut) { $links += Join-Path ([Environment]::GetFolderPath("Desktop")) "Voxium.lnk" }
foreach ($l in $links) {
    $s = $shell.CreateShortcut($l); $s.TargetPath = Join-Path $Destination "Voxium.exe"
    $s.WorkingDirectory = $Destination; $s.Description = "Voxium — conversor de voz em tempo real"; $s.Save()
}
Write-Host "Voxium instalado em $Destination"
Write-Host "Para usar no Discord/OBS/jogos, instale um cabo de áudio virtual (ex.: VB-CABLE) — veja o README."
