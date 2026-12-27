# Builds the Linux release: SecondHunt-<version>-x86_64.AppImage (+ .sha256), one file holding SecondHunt (a
# self-contained .NET app, precompiled, for x86-64 Linux), its native libraries (GLFW, miniaudio, SDL3, ICU), the licence
# and every third-party notice. One command, from Windows (the AppImage step runs in WSL) or on Linux:
#   powershell -ExecutionPolicy Bypass -File src\SecondHunt.Desktop\Publish-Linux.ps1 -Version 0.7.0-beta
# The AppImage step is Linux/build-appimage.sh, which says what it needs in its kit folder (-Kit, a path inside Linux).
# The files land in -OutDir (default: the repo's out\ folder, which git ignores). -Dev: a developer build in the plain
# folder only (<OutDir>\linux-x64\Second Hunt), no AppImage: it takes the launch arguments and keeps its own data folder.
param(
    [string]$Version = "0.1.0-beta",
    [string]$OutDir = "",
    [string]$Distro = "Ubuntu-24.04",
    [string]$Kit = "/root/aibuild",
    [switch]$Dev
)
$ErrorActionPreference = "Stop"

$project = Join-Path $PSScriptRoot "SecondHunt.Desktop.csproj"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
if ($OutDir -eq "") { $OutDir = Join-Path $repo "out" }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$numeric = ($Version -split "-")[0]
$stage = Join-Path $OutDir "linux-x64"
$app = Join-Path $stage "Second Hunt"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force $app | Out-Null

dotnet publish $project -c Release -r linux-x64 --self-contained true `
    -p:MphLinux=true -p:MphPublic=$((-not $Dev).ToString().ToLowerInvariant()) `
    -p:PublishReadyToRun=true `
    -p:Version=$numeric -p:InformationalVersion=$Version `
    -o $app
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
Get-ChildItem $app -Filter *.pdb | Remove-Item

Copy-Item (Join-Path $repo "LICENSE") (Join-Path $app "LICENSE.txt")
Copy-Item (Join-Path $repo "NOTICE-fork.md") (Join-Path $app "NOTICE-fork.txt")
Copy-Item (Join-Path $repo "THIRD_PARTY_NOTICES.md") (Join-Path $app "THIRD_PARTY_NOTICES.txt")
$licenses = Join-Path $app "licenses"
New-Item -ItemType Directory -Force $licenses | Out-Null
$userHome = if ($env:USERPROFILE) { $env:USERPROFILE } else { $env:HOME }
$nuget = Join-Path $userHome ".nuget/packages"
$runtime = Get-ChildItem (Join-Path $nuget "microsoft.netcore.app.runtime.linux-x64") | Sort-Object Name | Select-Object -Last 1
Copy-Item (Join-Path $runtime.FullName "LICENSE.TXT") (Join-Path $licenses "dotnet-runtime-LICENSE.txt")
Copy-Item (Join-Path $runtime.FullName "THIRD-PARTY-NOTICES.TXT") (Join-Path $licenses "dotnet-runtime-THIRD-PARTY-NOTICES.txt")
$glfw = Get-ChildItem (Join-Path $nuget "opentk.redist.glfw") | Sort-Object Name | Select-Object -Last 1
Copy-Item (Join-Path $glfw.FullName "COPYING.md") (Join-Path $licenses "glfw-LICENSE.txt")

if ($Dev) { Write-Host "folder:  $app (developer build, no AppImage)"; return }

$script = Join-Path $PSScriptRoot "Linux/build-appimage.sh"
$icon = Join-Path $PSScriptRoot "Linux/second-hunt.png"
if ($IsLinux) {
    & bash $script $app $Version $icon $OutDir $Kit
} else {
    # C:\x\y -> /mnt/c/x/y, as WSL mounts the drives
    function ConvertTo-WslPath([string]$p) { "/mnt/" + $p.Substring(0, 1).ToLowerInvariant() + $p.Substring(2).Replace("\", "/") }
    # (a Windows checkout may have given the script CRLF line ends, which bash refuses)
    $lf = Join-Path $stage "build-appimage.sh"
    [IO.File]::WriteAllText($lf, [IO.File]::ReadAllText($script).Replace("`r`n", "`n"))
    & wsl.exe -d $Distro -u root --cd / -- bash (ConvertTo-WslPath $lf) (ConvertTo-WslPath $app) $Version (ConvertTo-WslPath $icon) (ConvertTo-WslPath $OutDir) $Kit
}
if ($LASTEXITCODE -ne 0) { throw "the AppImage step failed" }
Remove-Item -Recurse -Force $stage
$image = Join-Path $OutDir "SecondHunt-$Version-x86_64.AppImage"
Write-Host "appimage: $image ($([math]::Round((Get-Item $image).Length / 1MB, 1)) MB)"
Write-Host "sha256:   $((Get-FileHash $image -Algorithm SHA256).Hash.ToLowerInvariant())"
