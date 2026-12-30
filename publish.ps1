<#
.SYNOPSIS
    Compila e publica o ClearRAM Pro como executável único (Self-Contained, win-x64).
.EXAMPLE
    .\publish.ps1
    .\publish.ps1 -FrameworkDependent
#>
[CmdletBinding()]
param(
    [switch]$FrameworkDependent,
    [string]$OutputDir = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error "SDK do .NET 8 não encontrado no PATH. Instale em https://dotnet.microsoft.com/download/dotnet/8.0"
    exit 1
}

$project = Join-Path $PSScriptRoot 'ClearRAMPro\ClearRAMPro.csproj'
$icon = Join-Path $PSScriptRoot 'ClearRAMPro\Assets\app.ico'

if (-not (Test-Path $icon)) {
    Write-Host "Gerando Assets\app.ico..." -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'ClearRAMPro\tools\generate-icon.ps1')
}

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }

Write-Host "Publicando ClearRAM Pro (win-x64, SelfContained=$selfContained)..." -ForegroundColor Cyan

dotnet publish $project `
    -c Release `
    -r win-x64 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishReadyToRun=true `
    -o $OutputDir

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$exe = Join-Path $OutputDir 'ClearRAM.exe'
$sizeMB = [Math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host ""
Write-Host "Build concluído com sucesso!" -ForegroundColor Green
Write-Host "Executável: $exe ($sizeMB MB)" -ForegroundColor Green
