<#
.SYNOPSIS
  Build reproduzível do Voxium: testes, publish win-x64 autocontido, cópia dos modelos, smoke test e ZIP.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\build.ps1            # completo
  powershell -ExecutionPolicy Bypass -File build\build.ps1 -SkipTests -NoZip
#>
param(
    [switch]$SkipTests,
    [switch]$NoZip,
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root "dist"
$out  = Join-Path $dist "Voxium"
$models = Join-Path $root "models"

function Step($msg) { Write-Host "`n== $msg" -ForegroundColor Cyan }
function Run($exe, [string[]]$argv) {
    & $exe @argv
    if ($LASTEXITCODE -ne 0) { throw "falhou ($LASTEXITCODE): $exe $($argv -join ' ')" }
}

Step "Pré-requisitos"
Run dotnet @("--version")
foreach ($f in @("contentvec.onnx", "rmvpe.onnx")) {
    if (-not (Test-Path (Join-Path $models $f))) { throw "models\$f ausente. Rode tools\model-prep (fetch_models.py + export_models.py) antes." }
}
if (-not (Get-ChildItem (Join-Path $models "voices") -Filter model.onnx -Recurse -ErrorAction SilentlyContinue)) { throw "nenhuma voz em models\voices" }

if (-not $SkipTests) {
    Step "Testes"
    Run dotnet @("test", "--project", (Join-Path $root "tests\Voxium.Tests"), "-c", $Configuration)
}

Step "Publish (win-x64, autocontido, arquivo único)"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$common = @("-c", $Configuration, "-r", "win-x64", "--self-contained", "true",
            "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:DebugType=none", "-p:GenerateDocumentationFile=false", "-o", $out)
Run dotnet (@("publish", (Join-Path $root "src\Voxium.App\Voxium.App.csproj")) + $common)
Run dotnet (@("publish", (Join-Path $root "src\Voxium.Cli\Voxium.Cli.csproj")) + $common)

# Nativas (onnxruntime/DirectML) vão dentro do exe e são extraídas pelo host: se ficassem soltas ou
# empacotadas sem extração, o Windows poderia carregar a onnxruntime.dll do System32 (Windows ML,
# versão diferente) e o processo cairia com access violation. Artefatos de depuração não são distribuídos.
Get-ChildItem $out -File | Where-Object { $_.Extension -in ".pdb", ".lib" -or $_.Name -like "DirectML.Debug*" } | Remove-Item
if (Get-ChildItem $out -Filter "onnxruntime*.dll") { throw "onnxruntime.dll solta no publish (esperado: dentro do exe)" }

Step "Modelos"
$dst = Join-Path $out "models"
New-Item -ItemType Directory -Force $dst | Out-Null
Copy-Item (Join-Path $models "contentvec.onnx"), (Join-Path $models "rmvpe.onnx") $dst
Copy-Item (Join-Path $models "voices") $dst -Recurse
Copy-Item (Join-Path $root "LICENSE"), (Join-Path $root "LICENSES.md") $out
if (Test-Path (Join-Path $root "README.md")) { Copy-Item (Join-Path $root "README.md") $out }
Copy-Item (Join-Path $PSScriptRoot "install.ps1"), (Join-Path $PSScriptRoot "uninstall.ps1") $out

Step "Smoke test do executável publicado"
$exe = Join-Path $out "Voxium.exe"
$p = Start-Process $exe -ArgumentList "--selftest" -Wait -PassThru -NoNewWindow
if ($p.ExitCode -ne 0) { throw "selftest falhou (exit $($p.ExitCode))" }

Step "Hashes"
$manifest = Get-ChildItem $out -Recurse -File | Sort-Object FullName | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.FullName.Substring($out.Length + 1)
}
$manifest | Set-Content (Join-Path $dist "SHA256SUMS.txt") -Encoding utf8
$manifest | Select-String "Voxium.exe|voxium-cli.exe" | Write-Host

if (-not $NoZip) {
    Step "ZIP"
    $ver = ([xml](Get-Content (Join-Path $root "Directory.Build.props"))).Project.PropertyGroup.Version | Select-Object -First 1
    $zip = Join-Path $dist "Voxium-$ver-win-x64.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    # tar.exe do Windows (bsdtar): o "tar" do Git/MSYS no PATH trata "C:\..." como host remoto.
    $tar = Join-Path $env:SystemRoot "System32\tar.exe"
    Push-Location $dist; try { Run $tar @("-a", "-c", "-f", (Split-Path -Leaf $zip), "Voxium") } finally { Pop-Location }
    Write-Host ("{0} ({1:N0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
}
Write-Host "`nOK: $out" -ForegroundColor Green
