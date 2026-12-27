<#
.SYNOPSIS
  Cleanly builds Tidewright (Pulsar client + Torch server) in Release and creates
  ready-to-publish release zips + SHA256SUMS.txt under dist/.
#>
[CmdletBinding()]
param(
    [switch]$SkipTorch
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    [xml]$verXml = Get-Content (Join-Path $root "Version.Build.props")
    $version = $verXml.Project.PropertyGroup.Version.Trim()
    $dist = Join-Path $root "dist"
    New-Item -ItemType Directory -Force -Path $dist | Out-Null

    Write-Host "Building Tidewright Pulsar (v$version)..." -ForegroundColor Cyan
    dotnet build "ClientPlugin\Tidewright.csproj" -c Release --no-incremental -v minimal
    if ($LASTEXITCODE -ne 0) { throw "Pulsar build failed (exit $LASTEXITCODE)" }

    $pulsarStage = Join-Path $dist "_stage_pulsar"
    if (Test-Path $pulsarStage) { Remove-Item $pulsarStage -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $pulsarStage | Out-Null
    Copy-Item "ClientPlugin\bin\client\net48\Tidewright.dll" $pulsarStage -Force
    Copy-Item "PluginHub\Tidewright.xml" $pulsarStage -Force
    Copy-Item "README.md" $pulsarStage -Force
    Copy-Item "CREDITS.md" $pulsarStage -Force

    $pulsarZip = Join-Path $dist "Tidewright-Pulsar-v$version.zip"
    if (Test-Path $pulsarZip) { Remove-Item $pulsarZip -Force }
    Compress-Archive -Path (Join-Path $pulsarStage "*") -DestinationPath $pulsarZip -CompressionLevel Optimal
    Remove-Item $pulsarStage -Recurse -Force
    Write-Host "Created: $pulsarZip" -ForegroundColor Green

    $artifacts = @($pulsarZip)

    if (-not $SkipTorch) {
        Write-Host "Building Tidewright Torch (v$version)..." -ForegroundColor Cyan
        dotnet build "TorchPlugin\TidewrightTorch.csproj" -c Release --no-incremental -v minimal
        if ($LASTEXITCODE -ne 0) { throw "Torch build failed (exit $LASTEXITCODE)" }

        $torchStage = Join-Path $dist "_stage_torch"
        if (Test-Path $torchStage) { Remove-Item $torchStage -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $torchStage | Out-Null
        Copy-Item "TorchPlugin\bin\Release\net48\TidewrightTorch.dll" $torchStage -Force
        Copy-Item "TorchPlugin\manifest.xml" $torchStage -Force

        $torchZip = Join-Path $dist "Tidewright-Torch-v$version.zip"
        if (Test-Path $torchZip) { Remove-Item $torchZip -Force }
        Compress-Archive -Path (Join-Path $torchStage "*") -DestinationPath $torchZip -CompressionLevel Optimal
        Remove-Item $torchStage -Recurse -Force
        Write-Host "Created: $torchZip" -ForegroundColor Green
        $artifacts += $torchZip
    }

    $sumsPath = Join-Path $dist "SHA256SUMS.txt"
    $lines = foreach ($a in $artifacts) {
        $h = (Get-FileHash $a -Algorithm SHA256).Hash.ToLowerInvariant()
        "$h  $(Split-Path -Leaf $a)"
    }
    Set-Content -Path $sumsPath -Value $lines -Encoding ASCII
    Write-Host "Wrote: $sumsPath" -ForegroundColor Green
    Get-Content $sumsPath | Write-Output
}
finally {
    Pop-Location
}
