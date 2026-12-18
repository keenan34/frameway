using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Text.RegularExpressions;
namespace Frameway;

// AI captions made on this PC with Whisper (whisper.cpp): nothing is sent anywhere.
// The NVIDIA build transcribes a minute of audio in about a second; without an NVIDIA GPU,
// or if it fails, Frameway's own ffmpeg runs the same model on the CPU (slower than real time).
partial class Viewer {
    const string ModelName="ggml-large-v3-turbo-q5_0.bin";
    const string ModelUrl="https://huggingface.co/ggerganov/whisper.cpp/resolve/main/"+ModelName;
#if !FRAMEWAY_STORE
    // Store builds never download code (Store policy 10.2.2); they bundle the Vulkan helper instead.
    const string GpuUrl="https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-win-cuda-12.4.0-x64.zip";
#endif
    static readonly string ModelDir=Path.Combine(Media.Root,"Models"),WhisperDir=Path.Combine(Media.Root,"Whisper"),CaptionDir=Path.Combine(Media.Root,"Captions");
    static string ModelPath=>Path.Combine(ModelDir,ModelName);
    static string WhisperCli=>Path.Combine(WhisperDir,"whisper-cli.exe");
    static bool Nvidia=>File.Exists(Path.Combine(Environment.SystemDirectory,"nvcuda.dll"));
    // Keyed by the file's full path in any capitalization (Open with and the explorer can spell it
    // differently) and its modified time. Captions saved under the older, case-sensitive key still load.
    static string CaptionPath(string file){
        var full=Path.GetFullPath(file);
        var key=Path.Combine(CaptionDir,Media.Id(full.ToUpperInvariant(),full)+".srt");
        if(!File.Exists(key)){var old=Path.Combine(CaptionDir,Media.Id(file)+".srt");if(File.Exists(old))try{File.Move(old,key);}catch{return old;}}
        return key;
    }
    string captionStatus="";
    int captionLift=-1;
    CancellationTokenSource? captionCancel;
    Process? captionProcess;

    // Whether the current file has saved captions; set when a file loads and when captions finish.
    bool captioned;
    bool HasCaptions=>index>=0&&!photo&&captioned;

    // C, the CC button and the menu all land here: make captions if there are none, otherwise show or hide them.
    void Captions(){
        if(index<0||photo)return;
        if(captionCancel!=null){CancelCaptions();return;}
        if(HasCaptions){
            prefs.Captions=!prefs.Captions;
            mp.Set("sub-visibility",prefs.Captions?"yes":"no");
            Tell(prefs.Captions?"Captions on":"Captions off");
            Redraw();return;
        }
        MakeCaptions(false);
    }
    void CancelCaptions(){
        captionCancel?.Cancel();
        try{if(captionProcess is {HasExited:false})captionProcess.Kill(true);}catch{}
    }
    // Called when a file finishes loading: bring back captions made earlier.
    // Captions from before the silence trimming get trimmed once, the first time they load.
    async void LoadCaptions(){
        if(!HasCaptions)return;
        var file=FileNow;var srt=CaptionPath(file);
        try{await Tighten(file,srt);}catch{}
        if(closing||FileNow!=file||!HasCaptions)return;
        mp.Cmd("sub-add",srt,prefs.Captions?"select":"auto","AI captions");
        mp.Set("sub-visibility",prefs.Captions?"yes":"no");
    }

    async void MakeCaptions(bool again){
        var file=FileNow;var srt=CaptionPath(file);
        if(again){try{File.Delete(srt);File.Delete(TightMark(srt));File.Delete(Original(srt));}catch{}if(FileNow==file)captioned=false;}
        captionCancel=new CancellationTokenSource();var token=captionCancel.Token;
        try{
            Directory.CreateDirectory(CaptionDir);
            if(!File.Exists(ModelPath))await Download(ModelUrl,ModelPath,"Downloading speech model",token);
            bool made=false;
#if FRAMEWAY_DEV || FRAMEWAY_STORE
            var log=Path.Combine(Media.Root,"caption-engine.log");
            File.WriteAllText(log,$"{DateTimeOffset.Now:u} Starting GPU captions\n");
            try{made=await OnGpu(file,srt,token);}
            catch(OperationCanceledException){throw;}
            catch(Exception ex){File.AppendAllText(log,ex.Message+"\n");}
            bool usedGpu=made;
            if(!made)File.AppendAllText(log,"GPU unavailable. Using FFmpeg CPU fallback.\n");
#else
            if(Nvidia){
                try{
                    if(!File.Exists(WhisperCli)){
                        var zip=Path.Combine(Media.Root,"whisper-cuda.zip");
                        await Download(GpuUrl,zip,"Downloading GPU captioner",token);
                        Status("Unpacking GPU captioner…");
                        await Task.Run(()=>Unpack(zip),token);
                        try{File.Delete(zip);}catch{}
                    }
                    made=await OnGpu(file,srt,token);
                }catch(OperationCanceledException){throw;}
                catch{made=false;}
            }
#endif
            if(!made)made=await OnCpu(file,srt,token);
            if(!made||!File.Exists(srt)){Tell("Captions could not be made for this file");return;}
            prefs.Captions=true;Save();
            if(FileNow==file){captioned=true;LoadCaptions();
#if FRAMEWAY_DEV || FRAMEWAY_STORE
                Tell(usedGpu?"Captions ready · GPU (Vulkan)":"Captions ready · CPU fallback");
#else
                Tell("Captions ready");
#endif
            }
            else Tell("Captions ready for "+Path.GetFileName(file));
        }catch(OperationCanceledException){Tell("Captions canceled");try{File.Delete(srt);}catch{}}
        catch(Exception ex){Tell("Captions failed: "+ex.Message);}
        finally{captionCancel=null;captionProcess=null;Status("");}
    }

    // whisper.cpp writes progress as "progress = 42%"; the audio goes in as 16 kHz mono WAV.
    async Task<bool> OnGpu(string file,string srt,CancellationToken token){
        var wav=Path.Combine(Path.GetTempPath(),"frameway-"+Media.Id(file)[..12]+".wav");
        try{
            Status("Preparing audio…");
            using(var a=Media.Run("-nostdin","-loglevel","error","-y","-i",file,"-vn","-ac","1","-ar","16000","-c:a","pcm_s16le",wav)){
                captionProcess=a;
                using var stop=token.Register(()=>{try{a.Kill();}catch{}});
                _=a.StandardOutput.ReadToEndAsync();await a.StandardError.ReadToEndAsync();await a.WaitForExitAsync();
                token.ThrowIfCancellationRequested();
                if(a.ExitCode!=0||!File.Exists(wav))return false; // e.g. a clip without sound
            }
#if FRAMEWAY_DEV || FRAMEWAY_STORE
            // The Store package bundles a self-contained GpuCaptions.exe; Frameway Dev runs GpuCaptions.dll on its own dotnet host.
            var helper=Path.Combine(AppContext.BaseDirectory,"GpuCaptions","GpuCaptions.exe");
            bool hosted=!File.Exists(helper);
            if(hosted)helper=Path.ChangeExtension(helper,".dll");
            var info=new ProcessStartInfo(hosted?Environment.ProcessPath!:helper){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(helper)!};
            if(hosted)info.ArgumentList.Add(helper);
            foreach(var x in new[]{ModelPath,wav,srt})info.ArgumentList.Add(x);
            bool active=false;
#else
            var info=new ProcessStartInfo(WhisperCli){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=WhisperDir};
            foreach(var x in new[]{"-m",ModelPath,"-f",wav,"-l","auto","-sns","-pp","-osrt","-of",srt[..^4],"-t",Math.Max(2,Environment.ProcessorCount/2).ToString()})info.ArgumentList.Add(x);
#endif
            using var p=Process.Start(info)!;captionProcess=p;
            using var kill=token.Register(()=>{try{p.Kill(true);}catch{}});
            Status("Making captions…");
            var progress=new Regex(@"progress\s*=\s*(\d+)%");
            var output=p.StandardOutput.ReadToEndAsync();
            string? line;
            while((line=await p.StandardError.ReadLineAsync())!=null){
#if FRAMEWAY_DEV || FRAMEWAY_STORE
                if(line.Contains("using Vulkan")&&line.Contains("backend")){
                    active=true;Status("Making captions on GPU (Vulkan)…");
                }
                if(line.Contains("Vulkan")||line.Contains("ggml_vulkan")||line.Contains("Exception")||line.Contains("failed"))
                    File.AppendAllText(Path.Combine(Media.Root,"caption-engine.log"),line+"\n");
                var m=progress.Match(line);
                if(m.Success&&active)Status($"Making captions on GPU {m.Groups[1].Value}%");
#else
                var m=progress.Match(line);
                if(m.Success)Status($"Making captions {m.Groups[1].Value}%");
#endif
            }
            await output;await p.WaitForExitAsync();
            token.ThrowIfCancellationRequested();
#if FRAMEWAY_DEV || FRAMEWAY_STORE
            File.AppendAllText(Path.Combine(Media.Root,"caption-engine.log"),$"Exit {p.ExitCode}, GPU active: {active}\n");
            return active&&p.ExitCode==0&&File.Exists(srt)&&new FileInfo(srt).Length>0;
#else
            return p.ExitCode==0&&File.Exists(srt);
#endif
        }finally{try{File.Delete(wav);}catch{}}
    }

    // Fallback: ffmpeg's whisper filter. Filter options can't hold "C:\", so paths are relative to Media.Root.
    async Task<bool> OnCpu(string file,string srt,CancellationToken token){
        Status("Making captions on the CPU (slower)…");
        var rel=Path.GetRelativePath(Media.Root,srt).Replace('\\','/');
        var model=Path.GetRelativePath(Media.Root,ModelPath).Replace('\\','/');
        var info=new ProcessStartInfo(File.Exists(Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe"))?Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe"):"ffmpeg.exe")
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Media.Root};
        foreach(var x in new[]{"-nostdin","-loglevel","error","-progress","pipe:1","-y","-i",file,"-vn","-af",$"whisper=model={model}:language=auto:queue=20:destination={rel}:format=srt","-f","null","-"})info.ArgumentList.Add(x);
        using var p=Process.Start(info)!;captionProcess=p;
        using var kill=token.Register(()=>{try{p.Kill(true);}catch{}});
        double total=duration;
        var err=p.StandardError.ReadToEndAsync();
        string? line;
        while((line=await p.StandardOutput.ReadLineAsync())!=null){
            if(total>0&&line.StartsWith("out_time_us=")&&long.TryParse(line[12..],out var us))
                Status($"Making captions on the CPU {Math.Clamp(us/1e6/total,0,1):0%}");
        }
        await err;await p.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        return p.ExitCode==0&&File.Exists(srt)&&new FileInfo(srt).Length>0;
    }

    async Task Download(string url,string path,string label,CancellationToken token){
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part=path+".part";
        using var http=new HttpClient{Timeout=Timeout.InfiniteTimeSpan};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Frameway");
        using var res=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,token);
        res.EnsureSuccessStatusCode();
        long size=res.Content.Headers.ContentLength??0,done=0;long next=0;
        await using(var src=await res.Content.ReadAsStreamAsync(token))
        await using(var dst=File.Create(part)){
            var buf=new byte[1<<20];int n;
            while((n=await src.ReadAsync(buf,token))>0){
                await dst.WriteAsync(buf.AsMemory(0,n),token);done+=n;
                if(Now>=next){next=Now+250;Status(size>0?$"{label} {done*100/size}%":$"{label} {done>>20} MB");}
            }
        }
        File.Move(part,path,true);
    }
#if !FRAMEWAY_STORE
    // The release zip keeps its files under Release\; only those are needed.
    static void Unpack(string zip){
        Directory.CreateDirectory(WhisperDir);
        using var a=ZipFile.OpenRead(zip);
        foreach(var e in a.Entries){
            if(e.Name=="")continue;
            e.ExtractToFile(Path.Combine(WhisperDir,e.Name),true);
        }
    }
#endif
    // Hollywood standard by default: white Arial with a thin black outline and soft shadow, no box,
    // bottom center (as in Netflix-style subtitles). The dark box is the Live Captions look.
    // Caption size in mpv's units (a 720-line frame), so it scales with the window: 20 is tiny, 100 is huge.
    const int SmallestCaption=20,LargestCaption=100;
    void CaptionStyle(){
        if(mp==null)return;
        mp.Try("sub-font",prefs.CaptionFont);
        mp.Try("sub-font-size",Math.Clamp(prefs.CaptionPoints,SmallestCaption,LargestCaption));
        // mpv colors are #AARRGGBB; the saved color is #RRGGBB.
        var color=prefs.CaptionColor.TrimStart('#');
        mp.Try("sub-color","#FF"+(color.Length==6?color:"FFFFFF"));
        mp.Try("sub-bold",prefs.CaptionBold?"yes":"no");
        mp.Try("sub-italic",prefs.CaptionItalic?"yes":"no");
        if(prefs.CaptionBox){
            mp.Try("sub-border-style","background-box");
            mp.Try("sub-back-color","#B0141414");
            mp.Try("sub-outline-size",8);
            mp.Try("sub-shadow-offset",0);
        }else{
            mp.Try("sub-border-style","outline-and-shadow");
            mp.Try("sub-outline-color","#FF000000");
            mp.Try("sub-outline-size",prefs.CaptionOutline?2.4:0);
            mp.Try("sub-shadow-color","#90000000");
            mp.Try("sub-shadow-offset",prefs.CaptionShadow?1.6:0);
            mp.Try("sub-blur",prefs.CaptionOutline||prefs.CaptionShadow?0.2:0);
        }
    }
    void CaptionMenu(System.Windows.UIElement? at=null){
        var m=new UI.Flyout();
        if(index>=0&&!photo){
            m.Header("Captions (AI, made on this PC)");
            if(captionCancel!=null)m.Item("Stop making captions",CancelCaptions);
            else if(HasCaptions){m.Toggle("Show captions",Captions,prefs.Captions);m.Item("Edit this caption…",EditCaption);m.Item("Edit captions file…",EditCaptionFile);m.Item("Remake captions",()=>MakeCaptions(true));}
            else m.Item("Make captions",Captions,keys:"C");
            m.Separator();
        }
        // Style choices keep the menu open and apply immediately, so the captions behind it update as you pick.
        void Apply(Action change){change();CaptionStyle();Save();}
        m.Header("Caption font");
        string[] fonts=["Arial","Segoe UI","Verdana","Calibri","Trebuchet MS"];
        foreach(var font in fonts)
            m.Choice("font",font=="Arial"?"Arial (Hollywood standard)":font,()=>Apply(()=>prefs.CaptionFont=font),prefs.CaptionFont==font);
        bool other=!fonts.Contains(prefs.CaptionFont);
        m.Item(other?prefs.CaptionFont+"…":"Other font…",()=>{
            using var d=new FontDialog{ShowEffects=false,AllowVerticalFonts=false,FontMustExist=true};
            try{d.Font=new Font(prefs.CaptionFont,20,(prefs.CaptionBold?FontStyle.Bold:0)|(prefs.CaptionItalic?FontStyle.Italic:0));}catch{}
            if(Ask(d)==DialogResult.OK)Apply(()=>{prefs.CaptionFont=d.Font.Name;prefs.CaptionBold=d.Font.Bold;prefs.CaptionItalic=d.Font.Italic;});
        },other);
        m.Separator().Header("Style");
        m.Toggle("Bold",()=>Apply(()=>prefs.CaptionBold=!prefs.CaptionBold),prefs.CaptionBold);
        m.Toggle("Italic",()=>Apply(()=>prefs.CaptionItalic=!prefs.CaptionItalic),prefs.CaptionItalic);
        m.Separator().Header("Color");
        (string name,string hex)[] colors=[("White (Hollywood standard)","#FFFFFF"),("Yellow","#FFE45C"),("Cyan","#5EE7FF"),("Green","#7CF08A")];
        bool custom=!colors.Any(c=>c.hex.Equals(prefs.CaptionColor,StringComparison.OrdinalIgnoreCase));
        foreach(var (name,hex) in colors)
            m.Choice("color",name,()=>Apply(()=>prefs.CaptionColor=hex),!custom&&hex.Equals(prefs.CaptionColor,StringComparison.OrdinalIgnoreCase));
        m.Item(custom?"Custom "+prefs.CaptionColor+"…":"Other color…",()=>{
            using var d=new ColorDialog{FullOpen=true,AnyColor=true};
            try{d.Color=ColorTranslator.FromHtml(prefs.CaptionColor);}catch{}
            if(Ask(d)==DialogResult.OK)Apply(()=>prefs.CaptionColor=$"#{d.Color.R:X2}{d.Color.G:X2}{d.Color.B:X2}");
        },custom);
        m.Separator().Header("Size");
        // Drag for big changes, scroll for one step at a time; saved when you let go.
        double span=LargestCaption-SmallestCaption;
        int Points(double f)=>(int)Math.Round(SmallestCaption+f*span);
        m.Slider("Size",(Math.Clamp(prefs.CaptionPoints,SmallestCaption,LargestCaption)-SmallestCaption)/span,f=>Points(f).ToString(),
            (f,final)=>{prefs.CaptionPoints=Points(f);CaptionStyle();if(final)Save();},1/span);
        m.Separator().Header("Look");
        m.Toggle("Outline",()=>Apply(()=>prefs.CaptionOutline=!prefs.CaptionOutline),prefs.CaptionOutline);
        m.Toggle("Shadow",()=>Apply(()=>prefs.CaptionShadow=!prefs.CaptionShadow),prefs.CaptionShadow);
        m.Toggle("Dark box behind text",()=>Apply(()=>prefs.CaptionBox=!prefs.CaptionBox),prefs.CaptionBox);
        m.Item("Hollywood standard look",()=>Apply(()=>{
            prefs.CaptionFont="Arial";prefs.CaptionColor="#FFFFFF";prefs.CaptionPoints=44;
            prefs.CaptionBold=prefs.CaptionItalic=prefs.CaptionBox=false;prefs.CaptionOutline=prefs.CaptionShadow=true;
        }));
        ShowMenu(m,at);
    }
    void Status(string s){
        if(IsDisposed)return;
        if(InvokeRequired){BeginInvoke(()=>Status(s));return;}
        captionStatus=s;Redraw();
    }
}
