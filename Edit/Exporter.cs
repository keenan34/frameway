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
    // h264 (MP4), hevc (MP4), prores (MOV), vp9 (WebM), wav or mp3 (sound only).
    public string Format{get;set;}="h264";
    // NVIDIA NVENC instead of the CPU encoder (H.264 and H.265 only).
    public bool Gpu{get;set;}
    // Target video bitrate in Mbps; 0 means constant quality (Crf).
    public double Bitrate{get;set;}
    // 2 = two-pass bitrate encoding (CPU encoders; NVENC uses its own multipass).
    public int Passes{get;set;}=1;
    // 10-bit H.265 or VP9 (better for graded log footage).
    public bool TenBit{get;set;}
    // ProRes: 0 Proxy, 1 LT, 2 422, 3 422 HQ.
    public int Prores{get;set;}=3;
    // DNxHR: 0 LB, 1 SQ, 2 HQ, 3 HQX (10-bit), 4 444 (10-bit).
    public int Dnx{get;set;}=2;
    // aac, pcm, opus, mp3 or none; "" picks the format's usual one.
    public string Audio{get;set;}="";
    public int AudioKbps{get;set;}=192;
    // Resize and grade on the GPU (libplacebo through Vulkan) and decode with the GPU where the format
    // allows, instead of FFmpeg's CPU filters. Off by default so the plain export stays CutLite's.
    public bool GpuProcess{get;set;}
    // Fast copy: the source's own container (".mov" or ".mp4"), set by the page.
    public string CopyExtension{get;set;}=".mov";
    // stems: one WAV per sound track (the page turns it into one job per track).
    public bool SoundOnly=>Format is "wav" or "mp3" or "stems";
    // png and tiff write a numbered frame per file (OutputPath holds a %05d pattern), with no sound.
    public bool Frames=>Format is "png" or "tiff";
    public string Extension=>Format switch{"copy"=>CopyExtension,"prores" or "dnxhr"=>".mov","vp9"=>".webm","wav" or "stems"=>".wav","mp3"=>".mp3","png"=>".png","tiff"=>".tif",_=>".mp4"};
    public string AudioCodec=>Frames?"none":Audio!=""?Audio:Format switch{"prores" or "dnxhr"=>"pcm","vp9"=>"opus","wav" or "stems"=>"pcm","mp3"=>"mp3",_=>"aac"};
    public string PixelFormat=>Format switch{
        "prores"=>"yuv422p10le",
        "dnxhr"=>Dnx switch{3=>"yuv422p10le",4=>"yuv444p10le",_=>"yuv422p"},
        "png"=>"rgb24","tiff"=>"rgb48le",
        "hevc" or "vp9" when TenBit=>"yuv420p10le",_=>"yuv420p"};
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

    // pass/log: for two-pass encoding (pass 1 writes no file).
    public static (List<string> args,double total,string graph) Build(Sequence project,ExportOptions o,int pass=0,string log=""){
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
                if(o.GpuProcess){
                    // One GPU pass: high-quality resize (Mitchell down, Spline36 up) and the clip's whole grade as one LUT.
                    var lut=Grade.Combined(clip);
                    f.Add($"libplacebo=w={N(tw)}:h={N(th)}:force_original_aspect_ratio=decrease:format=rgba"+(lut!=null?$":lut={Grade.Relative(lut)}:lut_type=normalized":""));
                }else{
                    f.Add($"scale={N(tw)}:{N(th)}:force_original_aspect_ratio=decrease");
                    f.AddRange(Grade.Filters(clip));f.Add("format=rgba");
                }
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
        var pix=o.PixelFormat;
        parts.Add($"[{current}]"+(graded
            ?$"format=rgb24,scale=out_color_matrix=bt709:out_range=tv,format={pix},setparams=colorspace=bt709:color_primaries=bt709:color_trc=bt709"
            :$"format={pix}")+"[vout]");
        int soundFrom=parts.Count;

        var tracks=AudioTracks(project.Tracks);
        // With the master muted no clip is heard: build no sound chains (unconnected ones would fail the graph,
        // as they also did in CutLite) and fall through to silence below.
        var audio=project.MasterMuted?[]:project.Clips.Where(c=>c.Type=="audio"&&!c.Muted&&tracks.TryGetValue(c.TrackId,out var ti)&&ti.active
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

        // Sound-only exports leave the picture out of the graph (an unused output would be an error).
        // With no sound written (picture sequences, "No sound"), the sound chains stay out of the graph too.
        var graph=string.Join(';',o.SoundOnly?parts.Skip(soundFrom):o.AudioCodec=="none"?parts.Take(soundFrom):parts);
        var args=new List<string>{"-y","-hide_banner","-loglevel","error","-progress","pipe:1"};
        // GPU decoding where the format allows it; FFmpeg falls back to the CPU on its own (4:2:2 H.264, ProRes).
        foreach(var p in inputs){if(o.GpuProcess)args.AddRange(["-hwaccel","auto"]);args.Add("-i");args.Add(p);}
        args.AddRange(["-filter_complex",graph]);
        // Maps first, then settings, as CutLite orders them.
        if(!o.SoundOnly)args.AddRange(["-map","[vout]"]);
        if(o.AudioCodec!="none")args.AddRange(["-map","[aout]"]);
        if(!o.SoundOnly){
            args.AddRange(VideoArgs(o,crf,preset,pass,log));
            if(graded)args.AddRange(["-color_primaries","bt709","-color_trc","bt709","-colorspace","bt709"]);
            args.AddRange(["-r",N(fps)]);
            // Pass 1 writes nothing: the null muxer discards the picture and the sound.
            if(pass==1){args.AddRange(["-f","null","NUL"]);return (args,total,graph);}
        }
        if(o.AudioCodec!="none")args.AddRange(AudioArgs(o));
        if(o.Extension is ".mp4" or ".mov")args.AddRange(["-movflags","+faststart"]);
        // Editing formats carry a start timecode, as cameras and editors expect.
        if(o.Format is "prores" or "dnxhr")args.AddRange(["-timecode","00:00:00:00"]);
        args.Add(o.OutputPath);
        return (args,total,graph);
    }

    // Encoder settings. The default (H.264, CPU, constant quality) is exactly CutLite's.
    static List<string> VideoArgs(ExportOptions o,int crf,string preset,int pass,string log){
        var a=new List<string>();
        string Mb(double m)=>N(Math.Round(m*1000))+"k";
        bool rate=o.Bitrate>0;
        switch(o.Format){
            case "prores":
                a.AddRange(["-c:v","prores_ks","-profile:v",Math.Clamp(o.Prores,0,3).ToString(),"-vendor","apl0","-pix_fmt","yuv422p10le"]);
                break;
            case "dnxhr":
                a.AddRange(["-c:v","dnxhd","-profile:v",new[]{"dnxhr_lb","dnxhr_sq","dnxhr_hq","dnxhr_hqx","dnxhr_444"}[Math.Clamp(o.Dnx,0,4)],"-pix_fmt",o.PixelFormat]);
                break;
            case "png":
                a.AddRange(["-c:v","png","-pix_fmt","rgb24"]);
                break;
            case "tiff":
                a.AddRange(["-c:v","tiff","-compression_algo","deflate","-pix_fmt","rgb48le"]);
                break;
            case "vp9":
                a.AddRange(["-c:v","libvpx-vp9","-row-mt","1","-deadline","good","-cpu-used",preset switch{"veryfast"=>"5","fast"=>"3","medium"=>"2",_=>"1"}]);
                if(rate)a.AddRange(["-b:v",Mb(o.Bitrate)]);else a.AddRange(["-crf",(crf+13).ToString(),"-b:v","0"]);
                a.AddRange(["-pix_fmt",o.PixelFormat]);
                if(pass>0)a.AddRange(["-pass",pass.ToString(),"-passlogfile",log]);
                break;
            default:{
                bool hevc=o.Format=="hevc";
                if(o.Gpu){
                    // NVENC: p1 (fastest) to p7 (best); quality mode uses constant quality (cq).
                    a.AddRange(["-c:v",hevc?"hevc_nvenc":"h264_nvenc","-preset",preset switch{"veryfast"=>"p2","fast"=>"p4","medium"=>"p5",_=>"p7"},"-tune","hq"]);
                    if(rate)a.AddRange(["-rc","vbr","-b:v",Mb(o.Bitrate),"-maxrate",Mb(o.Bitrate*1.5),"-bufsize",Mb(o.Bitrate*2)]);
                    else a.AddRange(["-rc","vbr","-cq",(crf+(hevc?2:1)).ToString(),"-b:v","0"]);
                    if(o.Passes>1)a.AddRange(["-multipass","fullres"]);
                    a.AddRange(["-pix_fmt",o.PixelFormat=="yuv420p10le"?"p010le":"yuv420p"]);
                }else if(hevc){
                    a.AddRange(["-c:v","libx265","-preset",preset]);
                    if(rate)a.AddRange(["-b:v",Mb(o.Bitrate),"-maxrate",Mb(o.Bitrate*1.5),"-bufsize",Mb(o.Bitrate*2)]);else a.AddRange(["-crf",(crf+4).ToString()]);
                    a.AddRange(["-pix_fmt",o.PixelFormat]);
                    if(pass>0)a.AddRange(["-x265-params",$"pass={pass}:stats={log}"]);
                }else{
                    a.AddRange(["-c:v","libx264","-preset",preset]);
                    if(rate)a.AddRange(["-b:v",Mb(o.Bitrate),"-maxrate",Mb(o.Bitrate*1.5),"-bufsize",Mb(o.Bitrate*2)]);else a.AddRange(["-crf",crf.ToString()]);
                    a.AddRange(["-pix_fmt","yuv420p"]);
                    if(pass>0)a.AddRange(["-pass",pass.ToString(),"-passlogfile",log]);
                }
                if(hevc)a.AddRange(["-tag:v","hvc1"]); // plays in Apple's players and Windows Photos
                break;
            }
        }
        return a;
    }
    static List<string> AudioArgs(ExportOptions o)=>o.AudioCodec switch{
        "pcm"=>["-c:a","pcm_s24le"],
        "opus"=>["-c:a","libopus","-b:a",$"{o.AudioKbps}k"],
        "mp3"=>["-c:a","libmp3lame","-b:a",$"{o.AudioKbps}k"],
        _=>["-c:a","aac","-b:a",$"{o.AudioKbps}k"],
    };
    // Two passes are a CPU-encoder feature in bitrate mode (NVENC does its own multipass in one run).
    public static bool TwoPass(ExportOptions o)=>o.Passes>1&&o.Bitrate>0&&!o.Gpu&&o.Format is "h264" or "hevc" or "vp9";

    // Expected file size in bytes. Bitrate mode is close to exact; quality mode is an estimate from
    // typical bits per pixel at that quality (real footage varies with detail and motion).
    public static double EstimateBytes(Sequence project,ExportOptions o){
        double seconds=TotalDuration(project);
        int w=o.Width>0?o.Width:project.Width,h=o.Height>0?o.Height:project.Height;
        double fps=o.Fps>0?o.Fps:project.Fps>0?project.Fps:30,pixels=(double)w*h*fps;
        double audio=o.AudioCodec switch{"none"=>0,"pcm"=>48000*2*24,_=>o.AudioKbps*1000.0};
        double video=0;
        if(!o.SoundOnly){
            if(o.Format=="prores"){
                // Apple's ProRes data rates at 1080p29.97, scaled by pixels per second.
                double mbps=o.Prores switch{0=>45,1=>102,2=>147,_=>220};
                video=mbps*1e6*pixels/(1920*1080*29.97);
            }else if(o.Format=="dnxhr"){
                // Avid's DNxHR data rates at 1080p29.97.
                double mbps=o.Dnx switch{0=>45,1=>145,2=>220,3=>220,_=>440};
                video=mbps*1e6*pixels/(1920*1080*29.97);
            }else if(o.Frames){
                // Compressed PNG is about half of raw 8-bit RGB; deflated 16-bit TIFF about 60% of raw.
                video=(o.Format=="png"?3*0.5:6*0.6)*8*pixels;
            }else if(o.Bitrate>0)video=o.Bitrate*1e6;
            else{
                double bpp=0.10*Math.Pow(2,(18-o.Crf)/6.0);
                if(o.Format=="hevc")bpp*=0.6;else if(o.Format=="vp9")bpp*=0.65;
                if(o.Gpu)bpp*=1.25;
                video=bpp*pixels;
            }
        }
        return (video+audio)/8*seconds*1.01;
    }

    // Can this PC encode on the NVIDIA GPU? Tried once with a tiny test frame.
    static bool? nvenc;
    public static async Task<bool> GpuAvailable(){
        if(nvenc is {} known)return known;
        try{
            var bundled=Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe");
            var info=new ProcessStartInfo(File.Exists(bundled)?bundled:"ffmpeg.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
            foreach(var a in new[]{"-v","error","-f","lavfi","-i","color=black:s=256x256:d=0.2","-c:v","h264_nvenc","-f","null","-"})info.ArgumentList.Add(a);
            using var p=Process.Start(info)!;
            _=p.StandardOutput.ReadToEndAsync();await p.StandardError.ReadToEndAsync();await p.WaitForExitAsync();
            nvenc=p.ExitCode==0;
        }catch{nvenc=false;}
        return nvenc.Value;
    }

    // ── Fast copy (smart render) ──
    // Possible when the sequence is only untouched cuts, one after another on V1 from 0, of files that share a
    // codec, size and frame rate, each with its own sound unchanged (or no sound at all). Returns why not, or null.
    public static string? CopyBlocker(Sequence p){
        var media=p.Media.ToDictionary(m=>m.Id);
        var pictures=p.Clips.Where(c=>c.Type!="audio").OrderBy(c=>c.Start).ToList();
        if(pictures.Count==0)return "there is no video on the timeline";
        if(pictures.Any(c=>c.Type!="video"))return "titles and photos have to be drawn";
        if(pictures.Any(c=>c.TrackId!="V1"))return "a second picture layer has to be composited";
        double at=0;
        foreach(var c in pictures){
            if(Math.Abs(c.Start-at)>0.02)return "there are gaps between clips";
            at=c.End;
            if(c.Speed!=1&&c.Speed!=0)return "a clip has a speed change";
            if(Grade.Graded(c))return "a clip is graded";
            if(c.Opacity<0.999||(c.Scale!=1&&c.Scale!=0)||c.PosX!=0||c.PosY!=0||c.Rotation!=0)return "a clip is moved, scaled, rotated or faded";
            if(c.Crop is {} k&&(k.Top>0||k.Bottom>0||k.Left>0||k.Right>0))return "a clip is cropped";
            if(c.FadeIn>0.01||c.FadeOut>0.01||c.DissolveIn>0.01||c.DissolveOut>0.01)return "a clip has a fade";
        }
        var sources=pictures.Select(c=>media.GetValueOrDefault(c.MediaId??"")).ToList();
        if(sources.Any(m=>m==null))return "a source file is missing";
        var f=sources[0]!;
        if(sources.Any(m=>m!.VideoCodec!=f.VideoCodec||m.Width!=f.Width||m.Height!=f.Height||Math.Abs(m.Fps-f.Fps)>0.01))return "the clips come from different kinds of files";
        var sound=p.Clips.Where(c=>c.Type=="audio").ToList();
        if(sound.Count>0){
            if(p.MasterMuted||Math.Abs(p.MasterVolumeDb)>0.05)return "the master volume is changed";
            if(p.Tracks.Any(t=>t.Type=="audio"&&(Math.Abs(t.VolumeDb)>0.05||Math.Abs(t.Pan)>0.01||t.Muted||t.Solo)))return "a sound track's volume or pan is changed";
            if(sound.Count!=pictures.Count)return "the sound is edited separately from the picture";
            foreach(var a in sound){
                if(!pictures.Any(v=>v.MediaId==a.MediaId&&Math.Abs(v.Start-a.Start)<0.001&&Math.Abs(v.Duration-a.Duration)<0.001&&Math.Abs(v.SourceIn-a.SourceIn)<0.001))
                    return "the sound is edited separately from the picture";
                if(Math.Abs(a.GainDb)>0.05||a.FadeIn>0.01||a.FadeOut>0.01||a.Muted||(a.Speed!=1&&a.Speed!=0))return "a clip's sound is changed";
            }
        }
        return null;
    }
    public static string? CopySourceExtension(Sequence p){
        var first=p.Clips.Where(c=>c.Type=="video").OrderBy(c=>c.Start).FirstOrDefault();
        var m=first==null?null:p.Media.Find(x=>x.Id==first.MediaId);
        var ext=m==null?".mov":Path.GetExtension(m.Path).ToLowerInvariant();
        return ext is ".mov" or ".mp4" or ".m4v" or ".mkv"?(ext==".m4v"?".mp4":ext):".mov";
    }
    // Copies each cut without re-encoding (starting at the keyframe before its in point), then joins them.
    static async Task<string?> RunCopy(Sequence p,ExportOptions o,Action<int> progress,CancellationToken token){
        var pictures=p.Clips.Where(c=>c.Type=="video").OrderBy(c=>c.Start).ToList();
        bool sound=p.Clips.Any(c=>c.Type=="audio");
        var dir=Path.Combine(Media.Root,"copy-parts");
        try{if(Directory.Exists(dir))Directory.Delete(dir,true);}catch{}
        Directory.CreateDirectory(dir);
        var list=new StringBuilder();
        for(int i=0;i<pictures.Count;i++){
            var c=pictures[i];var m=p.Media.Find(x=>x.Id==c.MediaId)!;
            var part=Path.Combine(dir,$"part{i:000}{o.Extension}");
            var args=new List<string>{"-y","-hide_banner","-loglevel","error","-progress","pipe:1","-ss",F3(c.SourceIn),"-i",m.Path,"-t",F3(c.Duration),
                "-map","0:v:0"};
            if(sound)args.AddRange(["-map","0:a:0?"]);
            args.AddRange(["-c","copy","-avoid_negative_ts","make_zero",part]);
            int k=i;
            var error=await RunOnce(args,c.Duration,pct=>progress((int)((k+pct/100.0)/(pictures.Count+1)*100)),token);
            if(error!=null)return error;
            list.Append($"file '{part.Replace("\\","/").Replace("'","'\\''")}'\n");
        }
        var listFile=Path.Combine(dir,"parts.txt");
        File.WriteAllText(listFile,list.ToString());
        var join=new List<string>{"-y","-hide_banner","-loglevel","error","-progress","pipe:1","-f","concat","-safe","0","-i",listFile,"-c","copy"};
        if(o.Extension is ".mov" or ".mp4")join.AddRange(["-movflags","+faststart"]);
        join.Add(o.OutputPath);
        var err=await RunOnce(join,TotalDuration(p),pct=>progress((int)((pictures.Count+pct/100.0)/(pictures.Count+1)*100)),token);
        try{Directory.Delete(dir,true);}catch{}
        return err;
    }
    // About the size of the copied stretches: each source's own data rate times the length used.
    public static double CopyBytes(Sequence p)=>p.Clips.Where(c=>c.Type=="video").Sum(c=>{
        var m=p.Media.Find(x=>x.Id==c.MediaId);
        if(m==null||m.Duration<=0||!File.Exists(m.Path))return 0;
        return new FileInfo(m.Path).Length/m.Duration*c.Duration;
    });

    // Runs the export with Frameway's bundled FFmpeg (working folder Media.Root, for the LUT paths).
    // progress gets 0..100; the task ends with null on success or FFmpeg's error text.
    public static async Task<string?> Run(Sequence project,ExportOptions o,Action<int> progress,CancellationToken token){
        if(o.Format=="copy")return await RunCopy(project,o,progress,token);
        var (args,total,_)=Build(project,o);
        if(!TwoPass(o))return await RunOnce(args,total,p=>progress(p),token);
        // Pass 1 studies the picture (no file, no sound); pass 2 writes the file with the bits where they count.
        Directory.CreateDirectory(Media.Root);
        const string log="export-pass"; // relative to Media.Root, where FFmpeg runs
        var error=await RunOnce(Build(project,o,1,log).args,total,p=>progress(p/2),token);
        if(error==null)error=await RunOnce(Build(project,o,2,log).args,total,p=>progress(50+p/2),token);
        try{foreach(var f in Directory.GetFiles(Media.Root,"export-pass*"))File.Delete(f);}catch{}
        return error;
    }
    static async Task<string?> RunOnce(List<string> args,double total,Action<int> progress,CancellationToken token){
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
