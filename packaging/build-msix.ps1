<#
.SYNOPSIS
  Builds the Microsoft Store package (MSIX) for Lyrics on Bar.

.DESCRIPTION
  Publishes the app (self-contained, x64 or arm64, precompiled), lays it out with Package.appxmanifest and the tile images,
  and packs it with makeappx from Microsoft's Windows SDK build tools (restored from NuGet).
  The Store signs the package itself, so the output is unsigned. Upload the .msix in Partner Center.

.EXAMPLE
  .\packaging\build-msix.ps1 -IdentityName "12345Publisher.LyricsonBar" -Publisher "CN=ABCD-1234" -PublisherDisplayName "Your name"
  Use the three values Partner Center shows under Product management > Product identity.
#>
param(
    [string]$IdentityName = "LyricsOnBar",
    [string]$Publisher = "CN=LyricsOnBarDev",
    [string]$PublisherDisplayName = "Lyrics on Bar",
    # x64 for Intel/AMD PCs, arm64 for Snapdragon (Copilot+) PCs. Upload both to Partner Center.
    [ValidateSet("x64", "arm64")]
    [string]$Arch = "x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$here = $PSScriptRoot
$out = Join-Path $here "out\$Arch"
$layout = Join-Path $out "layout"

# 1. Version: the app's <Version> plus a fourth part of 0 (the Store requires the last part to be 0).
[xml]$csproj = Get-Content (Join-Path $root "src\LyricsOnBar\LyricsOnBar.csproj")
$version = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$msixVersion = "$version.0"
Write-Host "Lyrics on Bar $msixVersion ($Arch)"

# 2. Publish into the package layout (a normal folder publish; the single-file exe is for the zip download).
# Antivirus or search indexing can hold a file for a moment; retry the cleanup a few times.
for ($try = 1; Test-Path $out; $try++) {
    try { Remove-Item -Recurse -Force $out -ErrorAction Stop }
    catch { if ($try -ge 10) { throw }; Start-Sleep -Seconds 2 }
}
dotnet publish (Join-Path $root "src\LyricsOnBar") -c Release -r "win-$Arch" --self-contained `
    -p:PublishSingleFile=false -p:DebugType=none -o $layout
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# 3. Manifest and tile images.
Copy-Item -Recurse (Join-Path $here "Images") (Join-Path $layout "Images")
$manifest = [IO.File]::ReadAllText((Join-Path $here "Package.appxmanifest"))
$manifest = $manifest.Replace("{{IdentityName}}", $IdentityName).Replace("{{Publisher}}", $Publisher).
    Replace("{{PublisherDisplayName}}", $PublisherDisplayName).Replace("{{Version}}", $msixVersion).Replace("{{Arch}}", $Arch)
[IO.File]::WriteAllText((Join-Path $layout "AppxManifest.xml"), $manifest, (New-Object Text.UTF8Encoding $false))

# 4. makeappx from the Windows SDK build tools NuGet package.
dotnet restore (Join-Path $here "tools.proj") | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Couldn't restore Microsoft.Windows.SDK.BuildTools" }
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE ".nuget\packages" }
$makeappx = Get-ChildItem (Join-Path $nuget "microsoft.windows.sdk.buildtools") -Recurse -Filter makeappx.exe |
    Where-Object { $_.FullName -match "\\x64\\" } | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $makeappx) { throw "makeappx.exe not found in the SDK build tools package" }

# 5. Resource index, so Windows picks the right logo size for each screen scale (Images\*.scale-NNN.png).
$makepri = Join-Path $makeappx.DirectoryName "makepri.exe"
$priConfig = Join-Path $out "priconfig.xml"
& $makepri createconfig /cf $priConfig /dq en-US /pv 10.0.0 /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri createconfig failed" }
& $makepri new /pr $layout /cf $priConfig /mn (Join-Path $layout "AppxManifest.xml") /of (Join-Path $layout "resources.pri") /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri new failed" }

# 6. Pack.
$msix = Join-Path $out "LyricsOnBar_$($msixVersion)_$Arch.msix"
& $makeappx.FullName pack /d $layout /p $msix /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed" }
Write-Host "Package: $msix"
