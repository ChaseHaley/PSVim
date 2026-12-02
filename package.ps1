param(
    # Defaults to the manifest's ModuleVersion; a release tag must match it.
    [string]$Version,
    [string]$OutDir = 'dist'
)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $manifestVersion = (Import-PowerShellDataFile -LiteralPath 'module\PSVim.psd1').ModuleVersion
    if (-not $Version) { $Version = $manifestVersion }
    if ($Version.TrimStart('v') -ne $manifestVersion) {
        throw "Version $Version does not match ModuleVersion $manifestVersion in module\PSVim.psd1"
    }

    dotnet build src\PSVim\PSVim.csproj -c Release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    dotnet run --project tests\PSVim.Tests\PSVim.Tests.csproj -c Release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $stage = Join-Path $OutDir 'stage\PSVim'
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $stage | Out-Null

    Copy-Item -LiteralPath 'module\PSVim.psd1' -Destination $stage -Force
    Copy-Item -LiteralPath 'module\PSVim.psm1' -Destination $stage -Force
    Copy-Item -LiteralPath 'src\PSVim\bin\Release\net8.0\PSVim.dll' -Destination $stage -Force

    $tag = if ($Version.StartsWith('v')) { $Version } else { "v$Version" }
    $zipPath = Join-Path $OutDir "PSVim-$tag.zip"
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Compress-Archive -Path "$stage\*" -DestinationPath $zipPath -Force

    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$zipPath.sha256" -Value "$hash  $(Split-Path $zipPath -Leaf)"

    Remove-Item -LiteralPath (Join-Path $OutDir 'stage') -Recurse -Force
    Write-Host "Packaged $zipPath ($hash)"
} finally {
    Pop-Location
}
