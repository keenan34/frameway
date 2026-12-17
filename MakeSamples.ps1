$ErrorActionPreference="Stop"
Set-Location $PSScriptRoot
if(!(Test-Path Samples)){New-Item -ItemType Directory Samples}
foreach($s in @('5760x4320','5952x3968','5088x3392')){
    $fps='30000/1001'
    $rate='200M'
    if($s -eq '5088x3392'){$fps='60000/1001';$rate='300M'}
    $file="Samples/$s.mov"
    if(Test-Path $file){continue}
    ffmpeg -n -nostdin -loglevel error -f lavfi -i "testsrc2=size=$($s):rate=$fps" -t 6 -pix_fmt p010le -c:v hevc_nvenc -preset p2 -profile:v main10 -b:v $rate -maxrate $rate -bufsize $rate -g 60 -tag:v hvc1 $file
    if($LASTEXITCODE){throw "Failed to generate $file"}
}
if(!(Test-Path Samples/Bars.jpg)){ffmpeg -n -nostdin -loglevel error -f lavfi -i "smptebars=size=1920x1080" -frames:v 1 Samples/Bars.jpg}
if(!(Test-Path Samples/short.mp4)){ffmpeg -n -loglevel error -nostdin -f lavfi -i "testsrc2=size=1280x720:rate=30" -f lavfi -i "sine=frequency=440" -t 2 -c:v libx264 -c:a aac -preset fast Samples/short.mp4}
