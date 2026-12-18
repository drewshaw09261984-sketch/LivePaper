param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$publishDir = Join-Path $repoRoot "publish\LivePaper"
if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}

dotnet publish "src\LivePaper.App\LivePaper.App.csproj" `
    --configuration $Configuration `
    --runtime win-x64 `
    --self-contained false `
    --output $publishDir

if ($LASTEXITCODE -ne 0) {
    throw "LivePaper publish failed with exit code $LASTEXITCODE."
}

Write-Host "Published LivePaper to $publishDir"
