<#
.SYNOPSIS
    Builds Frameway from source.

.DESCRIPTION
    Downloads the two native pieces Frameway plays with (the mpv engine and FFmpeg) on the first run,
    then publishes a self-contained Frameway.exe into Release\. With -Installer it also builds
    Setup\Frameway-Setup.msi, a per-user installer that adds Start menu and desktop shortcuts.
    With -Msix it builds Setup\Frameway.msix, the Microsoft Store package (identity from
    Package\identity.json; the Store signs it on upload).

    Needs Windows 10 or 11 (x64), the .NET 8 SDK, and an internet connection for the first build.
    -Msix also needs the Windows 10/11 SDK (for makeappx and makepri).

.EXAMPLE
    .\build.ps1                 # Release\Frameway.exe
.EXAMPLE
    .\build.ps1 -Installer      # also Setup\Frameway-Setup.msi
.EXAMPLE
    .\build.ps1 -Msix           # also Setup\Frameway.msix for the Microsoft Store
.EXAMPLE
    .\build.ps1 -Msix -TestSign # sign it with a local test certificate to sideload it
.EXAMPLE
    .\build.ps1 -Clean          # remove downloads and build output first
#>
param([switch]$Installer,[switch]$Msix,[switch]$TestSign,[switch]$Clean)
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
    foreach($p in 'deps','Release','Setup','bin','obj','libmpv-2.dll','Package\out'){if(Test-Path $p){Remove-Item $p -Recurse -Force}}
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
& dotnet publish Frameway.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $Out -nologo
if($LASTEXITCODE -ne 0){throw 'The build failed; see the errors above.'}
Copy-Item $ffmpeg $Out -Force
Get-ChildItem $Out -Filter *.pdb|Remove-Item -Force
$version=(Get-Item (Join-Path $Out 'Frameway.exe')).VersionInfo.ProductVersion
Write-Host "  Release\Frameway.exe ($version)"

if($Installer){
    Step 'Building the installer'
    & dotnet tool restore|Out-Null
    if($LASTEXITCODE -ne 0){throw 'Could not install the WiX tool (dotnet tool restore).'}
    New-Item -ItemType Directory -Force 'Setup'|Out-Null
    & dotnet tool run wix build Installer.wxs -arch x64 -o 'Setup\Frameway-Setup.msi'
    if($LASTEXITCODE -ne 0){throw 'The installer build failed; see the errors above.'}
    Write-Host '  Setup\Frameway-Setup.msi'
}

if($Msix){
    Step 'Building the Microsoft Store package'
    $kits=Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    function SdkTool($name){
        $tool=Get-ChildItem (Join-Path $kits "*\x64\$name") -ErrorAction SilentlyContinue|Where-Object{$_.Directory.Parent.Name -match '^\d+(\.\d+)+$'}|
            Sort-Object{[version]$_.Directory.Parent.Name} -Descending|Select-Object -First 1
        if(-not $tool){throw "$name was not found. Install the Windows SDK from https://developer.microsoft.com/windows/downloads/windows-sdk/ and run this again."}
        $tool.FullName
    }
    $makeappx=SdkTool 'makeappx.exe'; $makepri=SdkTool 'makepri.exe'
    $pkg=Join-Path $PSScriptRoot 'Package\out'
    if(Test-Path $pkg){Remove-Item -LiteralPath $pkg -Recurse -Force}

    # Store builds bundle the Vulkan caption helper instead of downloading one (Store policy 10.2.2).
    & dotnet publish Frameway.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:FramewayStore=true -o $pkg -nologo
    if($LASTEXITCODE -ne 0){throw 'The Store build failed; see the errors above.'}
    & dotnet publish GpuCaptions\GpuCaptions.csproj -c Release -r win-x64 --self-contained true -p:UseAppHost=true -o (Join-Path $pkg 'GpuCaptions') -nologo
    if($LASTEXITCODE -ne 0){throw 'The caption helper build failed; see the errors above.'}
    Copy-Item $ffmpeg $pkg -Force
    Get-ChildItem $pkg -Recurse -Filter *.pdb|Remove-Item -Force
    Copy-Item (Join-Path $PSScriptRoot 'Package\Assets') $pkg -Recurse -Force

    # The Store wants four-part versions ending in .0.
    $id=Get-Content (Join-Path $PSScriptRoot 'Package\identity.json') -Raw|ConvertFrom-Json
    $appVersion=([xml](Get-Content (Join-Path $PSScriptRoot 'Frameway.csproj') -Raw)).Project.PropertyGroup.Version|Where-Object{$_}|Select-Object -First 1
    $parts=@($appVersion.Split('.'))+@('0','0')
    $packageVersion="$($parts[0]).$($parts[1]).$($parts[2]).0"
    $manifest=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Package\AppxManifest.xml'))
    $manifest=$manifest.Replace('$Name$',$id.name).Replace('$Publisher$',$id.publisher).Replace('$PublisherDisplayName$',$id.publisherDisplayName).Replace('$Version$',$packageVersion)
    [IO.File]::WriteAllText((Join-Path $pkg 'AppxManifest.xml'),$manifest,(New-Object Text.UTF8Encoding $false))

    # resources.pri lets Windows pick the right logo size (scale-100/200, targetsize-16..256).
    $priConfig=Join-Path $Deps 'priconfig.xml'
    & $makepri createconfig /cf $priConfig /dq en-US /pv 10.0.0 /o|Out-Null
    if($LASTEXITCODE -ne 0){throw 'makepri createconfig failed.'}
    # One package, not a bundle: keep every logo size in resources.pri instead of split resource packs.
    $config=[xml](Get-Content $priConfig -Raw)
    $config.resources.packaging|Where-Object{$_}|ForEach-Object{[void]$_.ParentNode.RemoveChild($_)}
    $config.Save($priConfig)
    & $makepri new /pr $pkg /cf $priConfig /mn (Join-Path $pkg 'AppxManifest.xml') /of (Join-Path $pkg 'resources.pri') /o|Out-Null
    if($LASTEXITCODE -ne 0){throw 'makepri could not index the package assets.'}

    New-Item -ItemType Directory -Force 'Setup'|Out-Null
    $msixFile=Join-Path $PSScriptRoot 'Setup\Frameway.msix'
    & $makeappx pack /d $pkg /p $msixFile /o|Out-Null
    if($LASTEXITCODE -ne 0){
        & $makeappx pack /d $pkg /p $msixFile /o
        throw 'makeappx could not build the package; see the errors above.'
    }
    Write-Host "  Setup\Frameway.msix ($packageVersion, $($id.name))"

    if($TestSign){
        # Only for trying the package on this PC: Smart App Control still blocks a self-signed package,
        # and the Store replaces this signature with Microsoft's. The test copy is named "Frameway (Test version)"
        # so it can't be mistaken for the Store release; Setup\Frameway.msix stays clean for upload.
        $signtool=SdkTool 'signtool.exe'
        $manifestPath=Join-Path $pkg 'AppxManifest.xml'
        [IO.File]::WriteAllText($manifestPath,$manifest.Replace('<DisplayName>Frameway</DisplayName>','<DisplayName>Frameway (Test version)</DisplayName>').Replace('DisplayName="Frameway"','DisplayName="Frameway (Test version)"'),(New-Object Text.UTF8Encoding $false))
        $msixFile=Join-Path $PSScriptRoot 'Setup\Frameway-test.msix'
        & $makeappx pack /d $pkg /p $msixFile /o|Out-Null
        if($LASTEXITCODE -ne 0){throw 'makeappx could not build the test package.'}
        $cert=Get-ChildItem Cert:\CurrentUser\My|Where-Object{$_.Subject -eq $id.publisher -and $_.NotAfter -gt (Get-Date)}|Select-Object -First 1
        if(-not $cert){
            $cert=New-SelfSignedCertificate -Type Custom -Subject $id.publisher -KeyUsage DigitalSignature -FriendlyName 'Frameway test signing' `
                -CertStoreLocation Cert:\CurrentUser\My -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}')
        }
        & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint /s My $msixFile|Out-Null
        if($LASTEXITCODE -ne 0){throw 'signtool could not sign the test package.'}
        $cer=Join-Path $PSScriptRoot 'Setup\Frameway-test.cer'
        Export-Certificate -Cert $cert -FilePath $cer|Out-Null
        Write-Host '  Setup\Frameway-test.msix, signed with a test certificate; to install it, trust Setup\Frameway-test.cer once (admin PowerShell):'
        Write-Host "    Import-Certificate -FilePath '$cer' -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
    }
}

$next=@('Run Release\Frameway.exe')
if($Installer){$next+='install Setup\Frameway-Setup.msi'}
if($Msix){$next+='upload Setup\Frameway.msix in Partner Center';if($TestSign){$next+='install Setup\Frameway-test.msix'}}
Write-Host "`nDone. $($next -join ', or ')." -ForegroundColor Green
