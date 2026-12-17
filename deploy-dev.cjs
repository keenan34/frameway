// Run with node deploy-dev.cjs on Windows. Never modifies UserChoice or the production install.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const join=path.join,exists=fs.existsSync;
process.chdir(__dirname);
const local=process.env.LOCALAPPDATA, dest=join(local,'Programs','Frameway-Dev');
const dotnet=join(process.env.ProgramFiles,'dotnet','dotnet.exe');
const dev=join(local,'Frameway Dev'),prod=join(local,'Frameway');
const stage=join(__dirname,'obj','DevPublish');
const exec=(file,args,opts={})=>cp.execFileSync(file,args,{stdio:'inherit',windowsHide:true,...opts});
const ps=code=>exec('powershell.exe',['-NoProfile','-NonInteractive','-Command',"$ErrorActionPreference='Stop';"+code]);
const formats=[...fs.readFileSync('Installer.wxs','utf8').matchAll(/Capabilities\\FileAssociations"\s+Name="(\.[a-z0-9]+)"/gi)].map(m=>m[1]);
if(new Set(formats).size!==32)throw Error('Review the installer format list before updating.');
if(!exists('libmpv-2.dll'))throw Error('Run the project build to acquire libmpv first.');
const ffmpeg=['deps/ffmpeg.exe','Release/ffmpeg.exe',join(dest,'ffmpeg.exe')].find(exists);
if(!ffmpeg)throw Error('Missing ffmpeg.exe. See build.ps1 for the pinned build.');
const env={...process.env,DOTNET_CLI_HOME:join(__dirname,'.sdk'),DOTNET_CLI_TELEMETRY_OPTOUT:'1'};
exec(dotnet,['publish','Frameway.csproj','-c','Release','-p:FramewayDev=true','-p:UseAppHost=false','-p:SelfContained=false','-p:PublishSingleFile=false','-p:Optimize=true','-o',stage],{env});
exec(dotnet,['publish','GpuCaptions/GpuCaptions.csproj','-c','Release','--source','https://api.nuget.org/v3/index.json','-o',join(stage,'GpuCaptions')],{env});
fs.copyFileSync(ffmpeg,join(stage,'ffmpeg.exe'));
fs.copyFileSync('Frameway.ico',join(stage,'Frameway.ico'));
const launcher='FramewayDev.exe';
exec(join(process.env.SystemRoot,'Microsoft.NET','Framework64','v4.0.30319','csc.exe'),
 ['/nologo','/target:winexe','/platform:x64','/optimize+','/win32icon:Frameway.ico','/out:'+join(stage,launcher),'Launcher/FramewayDev.cs']);
for(const file of ['Frameway.dll','Frameway.deps.json','Frameway.runtimeconfig.json','libmpv-2.dll','ffmpeg.exe','Frameway.ico'])
 if(!exists(join(stage,file)))throw Error('Incomplete build: '+file);
if(exists(join(stage,'Frameway.exe')))throw Error('Unexpected apphost in DevPublish');
fs.mkdirSync(dev,{recursive:true});
for(const name of ['Models']){
 const source=join(prod,name),out=join(dev,name);
 if(exists(source)&&!exists(out))fs.cpSync(source,out,{recursive:true,errorOnExist:true,force:false});
}
fs.mkdirSync(path.dirname(dest),{recursive:true});
const scratch=fs.mkdtempSync(dest+'.stage-');
const previous=dest+'.previous-'+Date.now();
const marker='frameway-dev.json';
if(exists(dest)&&!exists(join(dest,marker)))throw Error('Refusing to replace an unmanaged directory.');
fs.cpSync(stage,scratch,{recursive:true});
fs.writeFileSync(join(scratch,marker),JSON.stringify({formats,updated:new Date()}));
const cwd=process.cwd();
const smoke=join(cwd,'obj','Dev smoke');
fs.mkdirSync(smoke,{recursive:true});
exec(join(scratch,'ffmpeg.exe'),['-v','error','-y','-f','lavfi','-i','color=c=blue:s=320x180','-frames:v','1',join(smoke,'Test frame.png')]);
const before=Date.now();
if(exists(dest))fs.renameSync(dest,previous);
try{
 fs.renameSync(scratch,dest);
 exec(join(dest,launcher),['--test',smoke],{timeout:25000});
 const log=join(dev,'check.log');
 const last=fs.readFileSync(log,'utf8').split('Start ').pop();
 if(fs.statSync(log).mtimeMs<before-1000||!last.includes('loaded=True')||!last.trim().endsWith('Done'))throw Error('Dev launch failed. Check Windows Code Integrity and the Dev logs.');
}catch(err){
 if(exists(dest))fs.renameSync(dest,dest+'.failed-'+Date.now());
 if(exists(previous))fs.renameSync(previous,dest);
 throw err;
}
ps(String.raw`
$dir=Join-Path $env:LOCALAPPDATA 'Programs\Frameway-Dev'
$launcher=Join-Path $dir 'FramewayDev.exe'
$icon='"'+(Join-Path $dir 'Frameway.ico')+'",0'
$cmd='"'+$launcher+'" "%1"'
$ws=New-Object -ComObject WScript.Shell
foreach($special in 'DesktopDirectory','Programs'){
 $link=$ws.CreateShortcut((Join-Path ([Environment]::GetFolderPath($special)) 'Frameway Dev.lnk'))
 $link.TargetPath=$launcher
 $link.Arguments=''
 $link.IconLocation=(Join-Path $dir 'Frameway.ico')+',0'
 $link.WorkingDirectory=$dir
 $link.Description='Frameway Dev'
 $link.Save()
}
function Write-FramewayValue($key,$name,$value){
 $k=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\'+$key)
 try{$k.SetValue($name,$value,[Microsoft.Win32.RegistryValueKind]::String)}finally{$k.Close()}
}
$cap='FramewayDev\Capabilities'
Write-FramewayValue $cap ApplicationName 'Frameway Dev'
Write-FramewayValue $cap ApplicationDescription 'Frameway Dev photo and video player'
Write-FramewayValue $cap ApplicationIcon $icon
$extensions=(Get-Content (Join-Path $dir 'frameway-dev.json') -Raw | ConvertFrom-Json).formats
foreach($ext in $extensions){
 $id='FramewayDev'+$ext
 $key='Classes\'+$id
 Write-FramewayValue $key '' ('Frameway Dev '+$ext.Substring(1).ToUpperInvariant())
 Write-FramewayValue ($key+'\DefaultIcon') '' $icon
 Write-FramewayValue ($key+'\shell\open') FriendlyAppName 'Frameway Dev'
 Write-FramewayValue ($key+'\shell\open\command') '' $cmd
 Write-FramewayValue ('Classes\'+$ext+'\OpenWithProgids') $id ''
 Write-FramewayValue ($cap+'\FileAssociations') $ext $id
}
Write-FramewayValue RegisteredApplications 'Frameway Dev' ('Software\'+$cap)
Write-Host "Frameway Dev ready. Registered $($extensions.Count) formats."
`);
if(exists(previous))console.log('Previous Dev build retained at '+previous);
