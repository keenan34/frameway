using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Frameway.Edit;

public sealed class ExportOptions {
    public int Width{get;set;}
    public int Height{get;set;}
    public double Fps{get;set;}
    public int Crf{get;set;}=18;
    public string Preset{get;set;}="fast";
    public string OutputPath{get;set;}="";
}

// CutLite's FFmpeg exporter (lib/ffmpeg-exporter.js), ported line for line so a project renders the same:
// a black base, each video track composited bottom to top (trim, speed, crop, scale, grade, opacity,
// fades, then overlay at the clip's position), titles drawn with drawtext, and the audio clips trimmed,
// sped up, gained, panned, faded, delayed into place and mixed.
static class Exporter {
    static string F3(double v)=>v.ToString("0.000",CultureInfo.InvariantCulture);
    static string F4(double v)=>v.ToString("0.0000",CultureInfo.InvariantCulture);
    static string F2(double v)=>v.ToString("0.00",CultureInfo.InvariantCulture);
    static string N(double v)=>v.ToString(CultureInfo.InvariantCulture);
    // JS Math.round rounds halves up (towards +infinity).
    static double Round(double v)=>Math.Floor(v+0.5);
    static double Clamp(double v,double min,double max)=>Math.Max(min,Math.Min(max,v));

    // FFmpeg filters for a clockwise quarter-turn rotation, or null for none.
    public static string? Turn(int rotation)=>(((rotation%360)+360)%360) switch{90=>"transpose=clock",180=>"hflip,vflip",270=>"transpose=cclock",_=>null};
    public static List<string> AtempoChain(double speed){
        double s=Clamp(double.IsFinite(speed)&&speed!=0?speed:1,0.25,4);
        var filters=new List<string>();
        if(Math.Abs(s-1)<0.001)return filters;
        while(s<0.5){filters.Add("atempo=0.5");s/=0.5;}
        while(s>2.0){filters.Add("atempo=2.0");s/=2.0;}
        if(Math.Abs(s-1)>=0.001)filters.Add("atempo="+F4(s));
        return filters;
    }
    public static string? FontPath(string? family){
        var candidates=new Dictionary<string,string[]>{
            ["Segoe UI"]=["C:/Windows/Fonts/segoeui.ttf","C:/Windows/Fonts/segoeuib.ttf"],
            ["Arial"]=["C:/Windows/Fonts/arial.ttf","C:/Windows/Fonts/arialbd.ttf"],
            ["Consolas"]=["C:/Windows/Fonts/consola.ttf"],
            ["Georgia"]=["C:/Windows/Fonts/georgia.ttf"],
            ["Impact"]=["C:/Windows/Fonts/impact.ttf"],
        };
        var list=(candidates.GetValueOrDefault(family??"Segoe UI")??[]).Concat(["C:/Windows/Fonts/segoeui.ttf","C:/Windows/Fonts/arial.ttf"]);
        foreach(var p in list)if(File.Exists(p)){var s=p.Replace('\\','/');int i=s.IndexOf(':');return i<0?s:s[..i]+"\\:"+s[(i+1)..];}
        return null;
    }
    static string EscapeDrawtext(string? text)=>(text??"").Replace("\\","\\\\").Replace(":","\\:").Replace("'","\\\\'").Replace("%","\\%").Replace("\r\n","\\n").Replace("\n","\\n");
    static string Color(string? hex,double alpha=1){
        var clean=(hex??"#ffffff").Replace("#","");
        var full=clean.Length==3?string.Concat(clean.Select(c=>$"{c}{c}")):clean.PadRight(6,'f')[..6];
        double a=Clamp(alpha,0,1);
        return a<1?$"0x{full}@{F2(a)}":$"0x{full}";
    }
    public static double TotalDuration(Sequence project){
        double end=0;
        foreach(var c in project.Clips)end=Math.Max(end,c.Start+c.Duration);
        return Math.Max(0.1,double.Parse(F3(end),CultureInfo.InvariantCulture));
    }
    // Which audio tracks are heard: with any track soloed, only soloed and unmuted ones.
    public static Dictionary<string,(bool active,double volumeDb,double pan)> AudioTracks(IEnumerable<Track> tracks){
        var audio=tracks.Where(t=>t.Type=="audio").ToList();
        bool solo=audio.Any(t=>t.Solo);
        return audio.ToDictionary(t=>t.Id,t=>(solo?t.Solo&&!t.Muted:!t.Muted,t.VolumeDb,Clamp(t.Pan,-1,1)));
    }

    public static (List<string> args,double total,string graph) Build(Sequence project,ExportOptions o){
        int width=(int)Math.Max(320,Round((o.Width>0?o.Width:project.Width>0?project.Width:1920)/2d)*2);
        int height=(int)Math.Max(180,Round((o.Height>0?o.Height:project.Height>0?project.Height:1080)/2d)*2);
        double fps=Clamp(o.Fps>0?o.Fps:project.Fps>0?project.Fps:30,10,120);
        int crf=(int)Clamp(o.Crf>0?o.Crf:18,12,35);
        string preset=o.Preset==""?"fast":o.Preset;
        double total=TotalDuration(project);
        var media=project.Media.ToDictionary(m=>m.Id);

        var inputs=new List<string>();
        int Input(string path){int i=inputs.IndexOf(path);if(i<0){inputs.Add(path);i=inputs.Count-1;}return i;}

        // V1 is the bottom layer; the list has V2 first, as the timeline shows it.
        var videoTracks=project.Tracks.Where(t=>t.Type=="video"&&t.Visible).ToList();
        var order=Enumerable.Reverse(videoTracks).ToList();
        var parts=new List<string>();
        bool graded=project.Clips.Any(c=>Grade.Graded(c)&&videoTracks.Any(t=>t.Id==c.TrackId));
        long frames=Math.Max(1,(long)Round(total*fps));
        parts.Add($"color=c=black:s={width}x{height}:r={N(fps)}:d={F3(total)},trim=end_frame={frames},format=rgba[base0]");
        string current="base0";int step=0;

        foreach(var track in order){
            foreach(var clip in project.Clips.Where(c=>c.TrackId==track.Id&&c.Visual).OrderBy(c=>c.Start)){
                double start=Math.Max(0,clip.Start),dur=Math.Max(0.05,clip.Duration==0?0.1:clip.Duration),end=start+dur;
                if(clip.Type=="title"){
                    var t=clip.Text??new TitleText();
                    var font=FontPath(t.FontFamily);
                    double size=Math.Max(12,Round((t.FontSize==0?56:t.FontSize)*(height/1080d)));
                    var color=Color(t.Color,Clamp(clip.Opacity,0,1));
                    double px=Round(clip.PosX/100*width),py=Round(clip.PosY/100*height);
                    string x=t.Align=="left"?$"w*0.08+{N(px)}":t.Align=="right"?$"w*0.92-text_w+{N(px)}":$"(w-text_w)/2+{N(px)}";
                    var p=new List<string>();
                    if(font!=null)p.Add($"fontfile='{font}'");
                    p.Add($"text='{EscapeDrawtext(string.IsNullOrEmpty(t.Content)?"Title":t.Content)}'");
                    p.Add($"fontsize={N(size)}");p.Add($"fontcolor={color}");
                    p.Add($"x={x}");p.Add($"y=(h-text_h)/2+{N(py)}");
                    p.Add($"enable='between(t,{F3(start)},{F3(end)})'");
                    if(t.BgEnabled){p.Add("box=1");p.Add($"boxcolor={Color(t.BgColor,Clamp(t.BgOpacity,0,1))}");p.Add($"boxborderw={N(Round(size*0.25))}");}
                    var next=$"vstep{++step}";
                    parts.Add($"[{current}]drawtext={string.Join(':',p)}[{next}]");
                    current=next;
                    continue;
                }
                if(clip.MediaId==null||!media.TryGetValue(clip.MediaId,out var m)||m.Path=="")continue;
                int input=Input(m.Path);
                double speed=Clamp(clip.Speed==0?1:clip.Speed,0.25,4),sourceIn=Math.Max(0,clip.SourceIn),sourceOut=sourceIn+dur*speed;
                var f=new List<string>();
                if(clip.Type=="image"||m.Kind=="image")f.Add($"loop=loop=-1:size=1:start=0,trim=duration={F3(dur)},setpts=PTS-STARTPTS,fps={N(fps)}");
                else f.Add($"trim=start={F3(sourceIn)}:end={F3(sourceOut)},setpts=(PTS-STARTPTS)/{F4(speed)},fps={N(fps)}");
                if(Turn(clip.Rotation) is {} turn)f.Add(turn);
                var crop=clip.Crop??new Crop();
                double cT=Clamp(crop.Top,0,45)/100,cB=Clamp(crop.Bottom,0,45)/100,cL=Clamp(crop.Left,0,45)/100,cR=Clamp(crop.Right,0,45)/100;
                if(cT>0||cB>0||cL>0||cR>0){
                    double wf=Math.Max(0.05,1-cL-cR),hf=Math.Max(0.05,1-cT-cB);
                    f.Add($"crop=iw*{F4(wf)}:ih*{F4(hf)}:iw*{F4(cL)}:ih*{F4(cT)}");
                }
                double scale=Clamp(clip.Scale==0?1:clip.Scale,0.1,4);
                double tw=Math.Max(2,Round(width*scale/2)*2),th=Math.Max(2,Round(height*scale/2)*2);
                f.Add($"scale={N(tw)}:{N(th)}:force_original_aspect_ratio=decrease");
                f.AddRange(Grade.Filters(clip));f.Add("format=rgba");
                double opacity=Clamp(clip.Opacity,0,1);
                if(opacity<0.999)f.Add($"colorchannelmixer=aa={F3(opacity)}");
                double fadeIn=Math.Max(clip.FadeIn,clip.DissolveIn),fadeOut=Math.Max(clip.FadeOut,clip.DissolveOut);
                if(fadeIn>0.01)f.Add($"fade=t=in:st=0:d={F3(Math.Min(fadeIn,dur))}:alpha=1");
                if(fadeOut>0.01){double fo=Math.Min(fadeOut,dur);f.Add($"fade=t=out:st={F3(Math.Max(0,dur-fo))}:d={F3(fo)}:alpha=1");}
                f.Add($"setpts=PTS+{F3(start)}/TB");
                var label=$"vclip{++step}";var after=$"vstep{step}";
                parts.Add($"[{input}:v]{string.Join(',',f)}[{label}]");
                double ox=Round(clip.PosX/100*width),oy=Round(clip.PosY/100*height);
                parts.Add($"[{current}][{label}]overlay=x=(W-w)/2+{N(ox)}:y=(H-h)/2+{N(oy)}:{(graded?"format=rgb:":"")}eof_action=pass:enable='between(t,{F3(start)},{F3(end)})'[{after}]");
                current=after;
            }
        }
        parts.Add($"[{current}]"+(graded
            ?"format=rgb24,scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,setparams=colorspace=bt709:color_primaries=bt709:color_trc=bt709"
            :"format=yuv420p")+"[vout]");

        var tracks=AudioTracks(project.Tracks);
        var audio=project.Clips.Where(c=>c.Type=="audio"&&!c.Muted&&tracks.TryGetValue(c.TrackId,out var ti)&&ti.active
            &&c.MediaId!=null&&media.TryGetValue(c.MediaId,out var m)&&m.Path!=""&&m.HasAudio).ToList();
        var labels=new List<string>();int astep=0;
        foreach(var clip in audio){
            var m=media[clip.MediaId!];var ti=tracks[clip.TrackId];
            int input=Input(m.Path);
            double start=Math.Max(0,clip.Start),dur=Math.Max(0.05,clip.Duration==0?0.1:clip.Duration);
            double speed=Clamp(clip.Speed==0?1:clip.Speed,0.25,4),sourceIn=Math.Max(0,clip.SourceIn),sourceOut=sourceIn+dur*speed;
            var a=new List<string>{$"atrim=start={F3(sourceIn)}:end={F3(sourceOut)}","asetpts=PTS-STARTPTS",
                "aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo"};
            a.AddRange(AtempoChain(speed));
            double gain=clip.GainDb+ti.volumeDb;
            if(Math.Abs(gain)>0.05)a.Add($"volume={F2(gain)}dB");
            if(Math.Abs(ti.pan)>0.01)a.Add($"pan=stereo|c0={F3(Math.Min(1,1-ti.pan))}*c0|c1={F3(Math.Min(1,1+ti.pan))}*c1");
            if(clip.FadeIn>0.01)a.Add($"afade=t=in:st=0:d={F3(Math.Min(clip.FadeIn,dur))}");
            if(clip.FadeOut>0.01){double fo=Math.Min(clip.FadeOut,dur);a.Add($"afade=t=out:st={F3(Math.Max(0,dur-fo))}:d={F3(fo)}");}
            long delay=(long)Round(start*1000);
            if(delay>0)a.Add($"adelay={delay}:all=1");
            var label=$"aclip{++astep}";
            parts.Add($"[{input}:a]{string.Join(',',a)}[{label}]");
            labels.Add($"[{label}]");
        }
        if(labels.Count>0&&!project.MasterMuted){
            var mix=labels.Count==1
                ?$"{labels[0]}apad=whole_dur={F3(total)},atrim=0:{F3(total)}"
                :$"{string.Concat(labels)}amix=inputs={labels.Count}:duration=longest:normalize=0,apad=whole_dur={F3(total)},atrim=0:{F3(total)}";
            var master=Math.Abs(project.MasterVolumeDb)>0.05?$",volume={F2(project.MasterVolumeDb)}dB":"";
            parts.Add($"{mix}{master},alimiter=limit=0.98[aout]");
        }else parts.Add($"anullsrc=r=48000:cl=stereo,atrim=0:{F3(total)}[aout]");

        var graph=string.Join(';',parts);
        var args=new List<string>{"-y","-hide_banner","-loglevel","error","-progress","pipe:1"};
        foreach(var p in inputs){args.Add("-i");args.Add(p);}
        args.AddRange(["-filter_complex",graph,"-map","[vout]","-map","[aout]","-c:v","libx264","-preset",preset,"-crf",crf.ToString(),"-pix_fmt","yuv420p"]);
        if(graded)args.AddRange(["-color_primaries","bt709","-color_trc","bt709","-colorspace","bt709"]);
        args.AddRange(["-r",N(fps),"-c:a","aac","-b:a","192k","-movflags","+faststart",o.OutputPath]);
        return (args,total,graph);
    }

    // Runs the export with Frameway's bundled FFmpeg (working folder Media.Root, for the LUT paths).
    // progress gets 0..100; the task ends with null on success or FFmpeg's error text.
    public static async Task<string?> Run(Sequence project,ExportOptions o,Action<int> progress,CancellationToken token){
        var (args,total,_)=Build(project,o);
        var bundled=Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe");
        var info=new ProcessStartInfo(File.Exists(bundled)?bundled:"ffmpeg.exe"){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Media.Root};
        foreach(var a in args)info.ArgumentList.Add(a);
        Directory.CreateDirectory(Media.Root);
        using var p=Process.Start(info)!;
        using var stop=token.Register(()=>{try{p.Kill();}catch{}});
        var error=new StringBuilder();
        var errors=Task.Run(async()=>{string? l;while((l=await p.StandardError.ReadLineAsync())!=null)lock(error)error.AppendLine(l);});
        string? line;
        while((line=await p.StandardOutput.ReadLineAsync())!=null){
            var kv=line.Split('=',2);
            if(kv.Length<2)continue;
            if(kv[0] is "out_time_us" or "out_time_ms"&&double.TryParse(kv[1],CultureInfo.InvariantCulture,out var us)&&total>0)
                progress((int)Clamp(Math.Round(us/1e6/total*100),0,99));
            else if(kv[0]=="progress"&&kv[1]=="end")progress(100);
        }
        await p.WaitForExitAsync();await errors;
        token.ThrowIfCancellationRequested();
        if(p.ExitCode==0){progress(100);return null;}
        lock(error)return error.ToString().Trim() is {Length:>0} e?e:$"FFmpeg stopped with code {p.ExitCode}";
    }
}
