#!/usr/bin/env pwsh
# Puts this repository's own FFmpeg build into native/<rid>/ for the tests: the shared libraries the
# bindings load, and the ffmpeg and ffprobe tools the integration tests check them against. It comes from
# the newest successful CI build of main, or from a local eng/build-ffmpeg.sh with -Build.
#
# Usage:  ./eng/fetch-ffmpeg.ps1 [-Rid <rid>] [-Build artifacts/native]
#         (-Rid defaults to the current machine's)
# Downloading needs the GitHub CLI, signed in or with GH_TOKEN set.
[CmdletBinding()]
param(
    [string]$Rid = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier,
    [string]$Build
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$native = Join-Path $root 'native'
$dest = Join-Path $native $Rid
$repository = 'Agash/FFmpeg.Interop'

if ($Build) {
    $source = Join-Path (Resolve-Path $Build) $Rid
    if (-not (Test-Path $source)) { throw "No FFmpeg build for $Rid in $Build." }
    Remove-Item $dest -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $native | Out-Null
    Copy-Item $source $dest -Recurse
    Write-Host "FFmpeg for $Rid from $source in $dest"
    return
}

$run = & gh run list --repo $repository --workflow build.yml --branch main --status success --limit 1 `
    --json databaseId --jq '.[0].databaseId'
if ($LASTEXITCODE -ne 0 -or -not $run) { throw 'No successful FFmpeg.Interop build of main.' }

$download = Join-Path ([IO.Path]::GetTempPath()) "ffmpeg-$Rid-$([Guid]::NewGuid().ToString('N'))"
try {
    & gh run download $run --repo $repository --name "ffmpeg-$Rid" --dir $download
    if ($LASTEXITCODE -ne 0) { throw "Build $run has no ffmpeg-$Rid." }

    # Unpacked in place, not moved from the temp directory: /tmp is often another filesystem, and moving a
    # directory across filesystems fails on the .so symlinks.
    Remove-Item $dest -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $native | Out-Null
    # On Windows a Git for Windows GNU tar earlier on PATH reads "C:" as a remote host; the bsdtar that
    # ships with Windows handles drive paths.
    $tar = if ($IsWindows) { Join-Path $env:SystemRoot 'System32/tar.exe' } else { 'tar' }
    & $tar -xzf (Join-Path $download "ffmpeg-$Rid.tar.gz") -C $native
    if ($LASTEXITCODE -ne 0) { throw "tar failed for ffmpeg-$Rid.tar.gz" }
}
finally {
    Remove-Item $download -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "FFmpeg for $Rid from build $run in $dest"
