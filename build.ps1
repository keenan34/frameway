<#
.SYNOPSIS
    Builds Frameway from source.

.DESCRIPTION
    Downloads the two native pieces Frameway plays with (the mpv engine and FFmpeg) on the first run,
    then publishes a framework-dependent Frameway.exe into Release\. With -Installer it also builds
    Setup\Frameway-Setup.msi, a per-user installer that adds Start menu and desktop shortcuts.

    Needs Windows 10 or 11 (x64), the .NET 8 SDK, and an internet connection for the first build.

.EXAMPLE
    .\build.ps1                 # Release\Frameway.exe
.EXAMPLE
    .\build.ps1 -Installer      # also Setup\Frameway-Setup.msi
.EXAMPLE
    .\build.ps1 -Clean          # remove downloads and build output first
#>
param([switch]$Installer,[switch]$Clean)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Set-Location $PSScriptRoot

# Pinned so every build plays and thumbnails the same way.
$MpvUrl='https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261210/mpv-dev-x86_64-20261210-git-afd386480c.7z'
$FfmpegUrl='https://github.com/GyanD/codexffmpeg/releases/download/9.0/ffmpeg-9.0-full_build.zip'
$Deps=Join-Path $PSScriptRoot 'deps'
$Out=Join-Path $PSScriptRoot 'Release'

function Step($text){Write-Host "`n> $text" -ForegroundColor Cyan}
function Download($url,$file){
    if(Test-Path $file){return}
    Write-Host "  downloading $(Split-Path $url -Leaf)"
    Invoke-WebRequest $url -OutFile "$file.part" -UseBasicParsing
    Move-Item "$file.part" $file -Force
}

if($Clean){
    Step 'Cleaning'
    foreach($p in 'deps','Release','Setup','bin','obj','libmpv-2.dll'){if(Test-Path $p){Remove-Item $p -Recurse -Force}}
}

Step 'Checking the .NET 8 SDK'
$sdk=(& dotnet --list-sdks 2>$null)|Where-Object{$_ -match '^8\.'}
if(-not $sdk){throw 'The .NET 8 SDK is required. Install it from https://dotnet.microsoft.com/download/dotnet/8.0 and run this again.'}
Write-Host "  found $(($sdk|Select-Object -Last 1).Split(' ')[0])"

New-Item -ItemType Directory -Force $Deps|Out-Null

Step 'Getting the mpv engine (libmpv-2.dll)'
if(-not(Test-Path 'libmpv-2.dll')){
    $archive=Join-Path $Deps 'mpv-dev.7z'
    Download $MpvUrl $archive
    tar -xf $archive -C $Deps libmpv-2.dll
    if($LASTEXITCODE -ne 0){throw 'Could not unpack libmpv-2.dll.'}
    Copy-Item (Join-Path $Deps 'libmpv-2.dll') 'libmpv-2.dll'
}
Write-Host '  ready'

Step 'Getting FFmpeg (thumbnails, frame saving, CPU captions)'
$ffmpeg=Join-Path $Deps 'ffmpeg.exe'
if(-not(Test-Path $ffmpeg)){
    $archive=Join-Path $Deps 'ffmpeg.zip'
    Download $FfmpegUrl $archive
    $unpacked=Join-Path $Deps 'ffmpeg'
    New-Item -ItemType Directory -Force $unpacked|Out-Null
    tar -xf $archive -C $unpacked
    if($LASTEXITCODE -ne 0){throw 'Could not unpack FFmpeg.'}
    Copy-Item (Get-ChildItem $unpacked -Recurse -Filter ffmpeg.exe|Select-Object -First 1).FullName $ffmpeg
    Remove-Item $unpacked -Recurse -Force
}
Write-Host '  ready'

Step 'Building Frameway'
$stage=Join-Path $PSScriptRoot ('obj\Publish-'+[guid]::NewGuid())
& dotnet publish Frameway.csproj -c Release -p:Optimize=true -o $stage -nologo
if($LASTEXITCODE){throw 'Player publish failed.'}
& dotnet publish GpuCaptions/GpuCaptions.csproj -c Release --source https://api.nuget.org/v3/index.json -o "$stage\GpuCaptions" -nologo
if($LASTEXITCODE){throw 'GPU helper publish failed.'}
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:Frameway.ico "/out:$stage\Frameway.exe" Launcher\Frameway.cs
if($LASTEXITCODE){throw 'Launcher build failed.'}
Copy-Item $ffmpeg $stage
if(Test-Path $Out){Move-Item -LiteralPath $Out -Destination ($stage+'.previous')}
Move-Item -LiteralPath $stage -Destination $Out

if($Installer){
    Step 'Building the installer'
    & dotnet tool restore --add-source https://api.nuget.org/v3/index.json |Out-Null
    if($LASTEXITCODE -ne 0){throw 'Could not install the WiX tool (dotnet tool restore).'}
    New-Item -ItemType Directory -Force 'Setup'|Out-Null
    & dotnet tool run wix build Installer.wxs -arch x64 -o 'Setup\Frameway-Setup.msi'
    if($LASTEXITCODE -ne 0){throw 'The installer build failed; see the errors above.'}
    Write-Host '  Setup\Frameway-Setup.msi'
}

Write-Host "`nDone. Run Release\Frameway.exe$(if($Installer){', or install Setup\Frameway-Setup.msi'})." -ForegroundColor Green
