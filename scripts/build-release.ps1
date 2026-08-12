param(
    [switch]$Prerelease
)

$ErrorActionPreference = "Stop"

$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$artifactRoot = Join-Path $projectRoot "artifacts"
$publishRoot = Join-Path $artifactRoot "publish"
$guiProjectPath = Join-Path $projectRoot "src\SpaceSimLocalizer.Gui\SpaceSimLocalizer.Gui.csproj"
[xml]$guiProject = Get-Content -Raw -LiteralPath $guiProjectPath
$releaseVersion = [string]$guiProject.Project.PropertyGroup.InformationalVersion
$distRoot = Join-Path $artifactRoot "dist-$releaseVersion"
$versionedGui = Join-Path $artifactRoot "SpaceSimLocalizer-$releaseVersion.exe"
$versionedCli = Join-Path $artifactRoot "SpaceSimLocalizer.Cli-$releaseVersion.exe"
$packSpecs = @(
    @{ Locale = "zh-CN"; Source = "zh-CN-safe-expanded" },
    @{ Locale = "ja-JP"; Source = "ja-JP" },
    @{ Locale = "fr-FR"; Source = "fr-FR" }
)

dotnet build (Join-Path $projectRoot "SpaceSimLocalizer.sln") -c Release
dotnet run --project (Join-Path $projectRoot "tests\SpaceSimLocalizer.Tests") -c Release
$reviewPath = Join-Path $projectRoot "docs\ui-review.json"
foreach ($pack in $packSpecs) {
    dotnet run --project (Join-Path $projectRoot "src\SpaceSimLocalizer.Cli") -c Release -- `
        coverage (Join-Path $projectRoot "translations\$($pack.Source)") $reviewPath --json
    if ($LASTEXITCODE -ne 0 -and -not $Prerelease -and $pack.Locale -eq "zh-CN") {
        throw "Stable release quality gate failed for $($pack.Locale)."
    }
}
foreach ($pack in $packSpecs) {
    $pack.Output = Join-Path $artifactRoot "SpaceSim-$($pack.Locale).sslpack"
    dotnet run --project (Join-Path $projectRoot "src\SpaceSimLocalizer.Cli") -c Release -- `
        build-pack (Join-Path $projectRoot "translations\$($pack.Source)") $pack.Output
}
dotnet publish (Join-Path $projectRoot "src\SpaceSimLocalizer.Gui") -c Release -o (Join-Path $publishRoot "gui")
dotnet publish (Join-Path $projectRoot "src\SpaceSimLocalizer.Cli") -c Release -o (Join-Path $publishRoot "cli")

New-Item -ItemType Directory -Path $distRoot -Force | Out-Null
Get-ChildItem -LiteralPath $distRoot -File -ErrorAction SilentlyContinue | Remove-Item -Force
Get-ChildItem -LiteralPath $publishRoot -Recurse -Filter "*.pdb" -File | Remove-Item -Force
$standaloneGui = Join-Path $artifactRoot "SpaceSimLocalizer.exe"
$standaloneCli = Join-Path $artifactRoot "SpaceSimLocalizer.Cli.exe"
$publishedGui = Join-Path $publishRoot "gui\SpaceSimLocalizer.exe"
$publishedCli = Join-Path $publishRoot "cli\SpaceSimLocalizer.Cli.exe"
Copy-Item -LiteralPath $publishedGui -Destination $versionedGui -Force
Copy-Item -LiteralPath $publishedCli -Destination $versionedCli -Force
Copy-Item -LiteralPath $versionedGui -Destination (Join-Path $distRoot "SpaceSimLocalizer.exe")
Copy-Item -LiteralPath $versionedCli -Destination (Join-Path $distRoot "SpaceSimLocalizer.Cli.exe")

$fixedOutputs = @()
try {
    Copy-Item -LiteralPath $versionedGui -Destination $standaloneGui -Force
    $fixedOutputs += $standaloneGui
} catch [System.IO.IOException] {
    Write-Warning "SpaceSimLocalizer.exe is in use. The versioned beta remains available at $versionedGui"
}
try {
    Copy-Item -LiteralPath $versionedCli -Destination $standaloneCli -Force
    $fixedOutputs += $standaloneCli
} catch [System.IO.IOException] {
    Write-Warning "SpaceSimLocalizer.Cli.exe is in use. The versioned beta remains available at $versionedCli"
}
foreach ($pack in $packSpecs) {
    Copy-Item -LiteralPath $pack.Output -Destination $distRoot
}
Copy-Item -LiteralPath (Join-Path $projectRoot "README.md") -Destination $distRoot
Copy-Item -LiteralPath (Join-Path $projectRoot "LICENSE") -Destination $distRoot
Copy-Item -LiteralPath (Join-Path $projectRoot "THIRD_PARTY_NOTICES.md") -Destination $distRoot
Copy-Item -LiteralPath (Join-Path $projectRoot "PRIVACY.md") -Destination $distRoot

$releaseZip = Join-Path $artifactRoot "SpaceSimLocalizer-win-x64.zip"
if (Test-Path -LiteralPath $releaseZip) { Remove-Item -LiteralPath $releaseZip -Force }
Compress-Archive -Path (Join-Path $distRoot "*") -DestinationPath $releaseZip -CompressionLevel Optimal

$workshopZip = Join-Path $artifactRoot "SpaceSimLocalizer-Workshop-Materials.zip"
if (Test-Path -LiteralPath $workshopZip) { Remove-Item -LiteralPath $workshopZip -Force }
Compress-Archive -Path `
    (Join-Path $projectRoot "workshop\*"), `
    (Join-Path $projectRoot "assets\branding\spacesim-localizer-cover.png") `
    -DestinationPath $workshopZip -CompressionLevel Optimal

$hashTargets = @($versionedGui, $versionedCli, $releaseZip, $workshopZip)
$hashTargets += $fixedOutputs
$hashTargets += $packSpecs | ForEach-Object { $_.Output }
$hashLines = foreach ($target in $hashTargets) {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($target))"
}
$hashLines | Set-Content -Encoding ascii (Join-Path $artifactRoot "SHA256SUMS.txt")

Write-Host "Release artifacts: $artifactRoot"
