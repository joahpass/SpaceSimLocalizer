$ErrorActionPreference = "Stop"

$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$artifactRoot = Join-Path $projectRoot "artifacts"
$publishRoot = Join-Path $artifactRoot "publish"
$guiProjectPath = Join-Path $projectRoot "src\SpaceSimLocalizer.Gui\SpaceSimLocalizer.Gui.csproj"
[xml]$guiProject = Get-Content -Raw -LiteralPath $guiProjectPath
$releaseVersion = [string]$guiProject.Project.PropertyGroup.Version
$distRoot = Join-Path $artifactRoot "dist-$releaseVersion"
$packPath = Join-Path $artifactRoot "SpaceSim-zh-CN.sslpack"

dotnet build (Join-Path $projectRoot "SpaceSimLocalizer.sln") -c Release
dotnet run --project (Join-Path $projectRoot "tests\SpaceSimLocalizer.Tests") -c Release
dotnet run --project (Join-Path $projectRoot "src\SpaceSimLocalizer.Cli") -c Release -- `
    build-pack (Join-Path $projectRoot "translations\zh-CN-safe-expanded") $packPath
dotnet publish (Join-Path $projectRoot "src\SpaceSimLocalizer.Gui") -c Release -o (Join-Path $publishRoot "gui")
dotnet publish (Join-Path $projectRoot "src\SpaceSimLocalizer.Cli") -c Release -o (Join-Path $publishRoot "cli")

New-Item -ItemType Directory -Path $distRoot -Force | Out-Null
Get-ChildItem -LiteralPath $distRoot -File -ErrorAction SilentlyContinue | Remove-Item -Force
Get-ChildItem -LiteralPath $publishRoot -Recurse -Filter "*.pdb" -File | Remove-Item -Force
Copy-Item -LiteralPath (Join-Path $publishRoot "gui\SpaceSimLocalizer.exe") -Destination $distRoot
Copy-Item -LiteralPath (Join-Path $publishRoot "cli\SpaceSimLocalizer.Cli.exe") -Destination $distRoot
Copy-Item -LiteralPath $packPath -Destination $distRoot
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

$hashTargets = @($releaseZip, $packPath, $workshopZip)
$hashLines = foreach ($target in $hashTargets) {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($target))"
}
$hashLines | Set-Content -Encoding ascii (Join-Path $artifactRoot "SHA256SUMS.txt")

Write-Host "Release artifacts: $artifactRoot"
