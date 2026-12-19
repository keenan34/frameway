using System.IO;
using System.Diagnostics;
using System.Text.Json;
using Frameway.Edit;

// Frameway editor tests. Each check prints a line; the exit code is the number of failures.
static class Tests {
    static int failed;
    static readonly string CutLite=Environment.GetEnvironmentVariable("CUTLITE")??@"C:\Users\Keenan\Desktop\CutLite";
    static void Check(string name,bool ok,string detail=""){
        Console.WriteLine($"{(ok?"pass":"FAIL")}  {name}{(detail==""?"":"  ("+detail+")")}");
        if(!ok)failed++;
    }
    // Runs a script with CutLite's modules and returns its stdout (JSON).
    static string? Node(string script){
        if(!Directory.Exists(CutLite))return null;
        var info=new ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,WorkingDirectory=CutLite};
        info.ArgumentList.Add("-e");info.ArgumentList.Add(script);
        try{
            using var p=Process.Start(info)!;
            var output=p.StandardOutput.ReadToEnd();var error=p.StandardError.ReadToEnd();
            p.WaitForExit();
            if(p.ExitCode!=0){Console.WriteLine(error);return null;}
            return output;
        }catch{return null;}
    }
    static int Main(){
        GradeMatchesCutLite();
        ProjectOperations();
        ExportMatchesCutLite();
        MediaAndRealExport();
        Console.WriteLine(failed==0?"\nAll checks passed.":$"\n{failed} check(s) failed.");
        return failed;
    }

    // Color: every profile, with and without a correction, at a spread of input colors, against lib/color.js.
    static readonly (string name,GradeSettings grade)[] Grades=[
        ("none",new()),
        ("light",new(){Exposure=1.3,Contrast=25,Highlights=-40,Shadows=30}),
        ("balance",new(){Temperature=35,Tint=-20,Saturation=-30,Hue=25,Red=10,Green=-5,Blue=15}),
        ("filmic",new(){Filmic=true,Exposure=-0.7,Saturation=20}),
    ];
    static void GradeMatchesCutLite(){
        var points=new List<double[]>();
        for(int i=0;i<=4;i++)for(int j=0;j<=4;j++)for(int k=0;k<=4;k++)points.Add([i/4.0,j/4.0,k/4.0]);
        points.Add([0.42,0.42,0.42]);points.Add([0.6,0.3,0.2]);
        var profiles=Grade.Profiles.Select(p=>p.id==""?"rec709":p.id).ToArray();
        var cases=profiles.SelectMany(p=>Grades.Select(g=>(p,g.name,g.grade))).ToArray();
        var json=JsonSerializer.Serialize(new{cases=cases.Select(c=>new object[]{c.p,c.grade}),points},Editor.Json);
        var output=Node($$"""
            const {correction}=require('./lib/color.js');
            const input={{json}};
            console.log(JSON.stringify(input.cases.map(([p,g])=>{const t=correction(p,g);return input.points.map(([r,gg,b])=>t(r,gg,b));})));
            """);
        if(output==null){Check("color matches CutLite",false,"Node or CutLite not found");return;}
        var expected=JsonSerializer.Deserialize<double?[][][]>(output)!;
        Span<double> o=stackalloc double[3];
        for(int c=0;c<cases.Length;c++){
            var t=Grade.Correction(cases[c].p,cases[c].grade);
            double worst=0;
            for(int i=0;i<points.Count;i++){
                t(points[i][0],points[i][1],points[i][2],o);
                for(int ch=0;ch<3;ch++){
                    double? want=expected[c][i][ch];
                    // JSON has no NaN: CutLite's NaN comes back as null.
                    double diff=want==null?(double.IsNaN(o[ch])?0:1):Math.Abs(o[ch]-want.Value);
                    worst=Math.Max(worst,diff);
                }
            }
            Check($"color {cases[c].p} {cases[c].name}",worst<1e-9,$"max diff {worst:0.###e+0}");
        }
    }

    // Export: the same projects through CutLite's buildExportArgs and Frameway's port give the same FFmpeg
    // arguments. LUT file names differ by design (each app caches its own tables), so they are masked.
    static readonly string[] ExportFixtures=[
        // CutLite's own test project (tests/exporter.test.js).
        """
        {"width":1280,"height":720,"fps":30,"masterVolumeDb":-1.5,"masterMuted":false,
         "tracks":[{"id":"V2","name":"V2","type":"video","visible":true},{"id":"V1","name":"V1","type":"video","visible":true},
          {"id":"A1","name":"A1","type":"audio","muted":false,"solo":false,"volumeDb":-3,"pan":-0.5},
          {"id":"A2","name":"A2","type":"audio","muted":true,"solo":false,"volumeDb":0,"pan":0}],
         "clips":[
          {"id":"c1","trackId":"V1","type":"video","mediaId":"m1","start":0,"duration":3,"sourceIn":1,"speed":1.5,"opacity":0.9,"scale":1.1,"posX":5,"posY":-5,
           "crop":{"top":5,"right":0,"bottom":5,"left":0},"fadeIn":0.4,"fadeOut":0.4},
          {"id":"t1","trackId":"V2","type":"title","start":0.5,"duration":2,"opacity":1,"posX":0,"posY":20,
           "text":{"content":"Hello: World","fontFamily":"Segoe UI","fontSize":48,"color":"#ffffff","bgEnabled":true,"bgColor":"#000000","bgOpacity":0.6}},
          {"id":"a1","trackId":"A1","type":"audio","mediaId":"m1","start":0,"duration":3,"sourceIn":1,"speed":1.5,"gainDb":2,"fadeIn":0.3,"fadeOut":0.3,"muted":false},
          {"id":"a2","trackId":"A2","type":"audio","mediaId":"m1","start":0,"duration":3,"sourceIn":0,"speed":1,"gainDb":0,"muted":false}],
         "media":[{"id":"m1","path":"C:/video1.mp4","kind":"video","hasVideo":true,"hasAudio":true,"duration":10}]}
        """,
        // Two music tracks mixed, a still photo, a graded V-Log clip on V2 and 0.25x slow motion.
        """
        {"width":3840,"height":2160,"fps":59.94,"masterVolumeDb":0,"masterMuted":false,
         "tracks":[{"id":"V2","name":"V2","type":"video","visible":true},{"id":"V1","name":"V1","type":"video","visible":true},
          {"id":"A1","name":"A1","type":"audio","muted":false,"solo":false,"volumeDb":0,"pan":0},
          {"id":"A2","name":"A2","type":"audio","muted":false,"solo":false,"volumeDb":-6,"pan":0.25}],
         "clips":[
          {"id":"v1","trackId":"V1","type":"video","mediaId":"m1","start":0,"duration":8,"sourceIn":2,"speed":0.25,"opacity":1,"scale":1,"posX":0,"posY":0},
          {"id":"p1","trackId":"V1","type":"image","mediaId":"m2","start":8,"duration":5,"sourceIn":0,"speed":1,"opacity":1,"scale":1,"posX":0,"posY":0,"fadeOut":1},
          {"id":"v2","trackId":"V2","type":"video","mediaId":"m1","start":2,"duration":4,"sourceIn":10,"speed":1,"opacity":0.5,"scale":0.4,"posX":30,"posY":-25,
           "conversion":"vlog709","grade":{"exposure":-0.5,"saturation":15}},
          {"id":"a1","trackId":"A1","type":"audio","mediaId":"m1","start":0,"duration":8,"sourceIn":2,"speed":0.25,"gainDb":-60,"muted":false},
          {"id":"s1","trackId":"A2","type":"audio","mediaId":"m3","start":0.75,"duration":12.25,"sourceIn":171.36,"speed":1,"gainDb":1.5,"fadeIn":2,"fadeOut":3,"muted":false}],
         "media":[{"id":"m1","path":"D:/Footage/P1033667.MOV","kind":"video","hasVideo":true,"hasAudio":true,"duration":60},
          {"id":"m2","path":"D:/Photos/still.jpg","kind":"image","hasVideo":true,"hasAudio":false,"duration":5},
          {"id":"m3","path":"D:/Music/song.wav","kind":"audio","hasVideo":false,"hasAudio":true,"duration":261.797}]}
        """];
    static string Mask(string s)=>System.Text.RegularExpressions.Regex.Replace(s,@"lut3d=file=[^:,\]]+","lut3d=file=LUT");
    static void ExportMatchesCutLite(){
        var options=new ExportOptions{Width=0,Height=0,Fps=0,Crf=20,Preset="veryfast",OutputPath="out.mp4"};
        for(int i=0;i<ExportFixtures.Length;i++){
            var json=ExportFixtures[i];
            var output=Node($$"""
                const {buildExportArgs}=require('./lib/ffmpeg-exporter.js');
                const project={{json}};
                const media=new Map(project.media.map(m=>[m.id,m]));
                const r=buildExportArgs(project,media,{crf:20,preset:'veryfast',outputPath:'out.mp4'});
                console.log(JSON.stringify(r.args));
                """);
            if(output==null){Check($"export {i+1} matches CutLite",false,"Node or CutLite not found");continue;}
            var want=JsonSerializer.Deserialize<string[]>(output)!.Select(Mask).ToArray();
            var got=Exporter.Build(Editor.Parse(json)!,options).args.Select(Mask).ToArray();
            int first=Enumerable.Range(0,Math.Min(want.Length,got.Length)).FirstOrDefault(k=>want[k]!=got[k],-1);
            bool same=want.Length==got.Length&&first<0;
            string detail=same?$"{got.Length} arguments":first>=0?$"arg {first}:\n  CutLite:  {want[first]}\n  Frameway: {got[first]}":$"{want.Length} vs {got.Length} arguments";
            Check($"export {i+1} matches CutLite",same,detail);
        }
        Check("atempo chain 0.25x",string.Join(",",Exporter.AtempoChain(0.25))=="atempo=0.5,atempo=0.5000");
    }

    // Synthetic media only (test pattern, tone, still): probe, waveform, then a real export of a small edit.
    static string Ffmpeg=>Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe");
    static bool Make(params string[] args){
        var info=new ProcessStartInfo(Ffmpeg){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};
        foreach(var a in new[]{"-y","-hide_banner","-loglevel","error"}.Concat(args))info.ArgumentList.Add(a);
        using var p=Process.Start(info)!;p.StandardError.ReadToEnd();p.WaitForExit();
        return p.ExitCode==0;
    }
    static void MediaAndRealExport(){
        if(!File.Exists(Ffmpeg)){Check("media tests",false,"deps\\ffmpeg.exe missing; run build.ps1 once");return;}
        var dir=Path.Combine(Path.GetTempPath(),"frameway-tests");Directory.CreateDirectory(dir);
        string clip=Path.Combine(dir,"pattern.mp4"),tone=Path.Combine(dir,"tone.wav"),still=Path.Combine(dir,"still.png");
        Make("-f","lavfi","-i","testsrc2=s=1280x720:r=30:d=4","-f","lavfi","-i","sine=f=440:d=4","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac","-shortest",clip);
        Make("-f","lavfi","-i","sine=f=220:d=6:sample_rate=48000",tone);
        Make("-f","lavfi","-i","testsrc=s=640x480:d=1","-frames:v","1",still);
        var v=MediaInfo.Probe(clip);var a=MediaInfo.Probe(tone);var s=MediaInfo.Probe(still);
        Check("probe video",v is {Kind:"video",HasVideo:true,HasAudio:true,Width:1280,Height:720}&&Math.Abs(v.Duration-4)<0.1&&Math.Abs(v.Fps-30)<0.01,
            v==null?"null":$"{v.Kind} {v.Width}x{v.Height} {v.Fps} fps {v.Duration}s audio={v.HasAudio} {v.VideoCodec}");
        Check("probe audio",a is {Kind:"audio",HasVideo:false,HasAudio:true}&&Math.Abs(a.Duration-6)<0.1,a==null?"null":$"{a.Kind} {a.Duration}s");
        Check("probe still",s is {Kind:"image",HasVideo:true,HasAudio:false,Width:640,Height:480,Duration:5},s==null?"null":$"{s.Kind} {s.Width}x{s.Height} {s.Duration}s");
        if(a!=null){
            var peaks=MediaInfo.Peaks(a).Result;
            Check("waveform has 40 peaks a second at the tone's level (1/8)",peaks!=null&&Math.Abs(peaks.Length-240)<=1&&Math.Abs(peaks.Max()-0.125)<0.01,peaks==null?"null":$"{peaks.Length} peaks, max {peaks.Max()}");
        }
        if(v==null||a==null||s==null)return;
        // Clip, cut at 2 s with the second half's sound removed, a title, the still with a fade, the tone on A2.
        var e=new Editor();
        e.SetResolution(1280,720,30);
        e.AddToTimeline(v,"V1",0);
        e.SetPlayhead(2);e.Select([]);e.SplitAtPlayhead();
        var tail=e.Project.Clips.First(c=>c.Type=="audio"&&c.Start==2);
        e.Select([tail.Id],false);e.DeleteSelected();
        var photo=e.AddToTimeline(s,"V1",4)[0];
        e.Update(photo.Id,c=>{c.Duration=2;c.FadeOut=1;});
        e.AddTitle(1);
        var music=e.AddToTimeline(a,"A2",0.5)[0];
        e.Update(music.Id,c=>{c.FadeIn=1;c.GainDb=-6;});
        var first=e.Project.Clips.First(c=>c.Type=="video"&&c.Start==0);
        e.Update(first.Id,c=>c.Conversion="vlog709");
        var output=Path.Combine(dir,"export.mp4");
        int last=-1;
        var error=Exporter.Run(e.Project,new ExportOptions{OutputPath=output,Crf=23,Preset="veryfast"},p=>last=p,default).Result;
        Check("export runs",error==null&&File.Exists(output)&&last==100,error??$"progress {last}");
        var r=error==null?MediaInfo.Probe(output):null;
        Check("export is 6.5 s 1280x720 with sound",r is {HasVideo:true,HasAudio:true,Width:1280,Height:720}&&Math.Abs(r.Duration-6.5)<0.1,
            r==null?"null":$"{r.Width}x{r.Height} {r.Duration}s audio={r.HasAudio}");
        Make("-ss","1.5","-i",output,"-frames:v","1",Path.Combine(dir,"export-1.5s.png"));
        Console.WriteLine($"      frame for a look: {Path.Combine(dir,"export-1.5s.png")}");
        // Every export format, rendered for real: codec, sound, and how close the size estimate is.
        bool gpu=Exporter.GpuAvailable().Result;
        var formats=new List<(string name,ExportOptions o,string codec)>{
            ("H.264 2-pass 4 Mbps",new(){Format="h264",Bitrate=4,Passes=2,Preset="veryfast"},"h264"),
            ("H.265 10-bit quality",new(){Format="hevc",TenBit=true,Crf=20,Preset="veryfast"},"hevc"),
            ("H.265 2-pass 3 Mbps",new(){Format="hevc",Bitrate=3,Passes=2,Preset="veryfast"},"hevc"),
            ("ProRes 422 HQ",new(){Format="prores",Prores=3},"prores"),
            ("VP9 quality",new(){Format="vp9",Crf=24,Preset="veryfast"},"vp9"),
            ("VP9 2-pass 2 Mbps",new(){Format="vp9",Bitrate=2,Passes=2,Preset="veryfast"},"vp9"),
            ("DNxHR HQ",new(){Format="dnxhr",Dnx=2},"dnxhd"),
            ("DNxHR HQX 10-bit",new(){Format="dnxhr",Dnx=3},"dnxhd"),
            ("Sound stem",new(){Format="stems"},""),
            ("WAV sound only",new(){Format="wav"},""),
            ("MP3 sound only",new(){Format="mp3",AudioKbps=256},""),
        };
        if(gpu){
            formats.Add(("H.264 NVENC quality",new(){Format="h264",Gpu=true,Crf=20,Preset="fast"},"h264"));
            formats.Add(("H.265 NVENC 10-bit 6 Mbps",new(){Format="hevc",Gpu=true,TenBit=true,Bitrate=6,Passes=2,Preset="fast"},"hevc"));
        }else Console.WriteLine("      (no NVIDIA encoder here; GPU formats skipped)");
        foreach(var (name,o,codec) in formats){
            o.OutputPath=Path.Combine(dir,"format-"+string.Concat(name.Where(char.IsLetterOrDigit))+o.Extension);
            var err=Exporter.Run(e.Project,o,_=>{},default).Result;
            var got=err==null?MediaInfo.Probe(o.OutputPath):null;
            double size=File.Exists(o.OutputPath)?new FileInfo(o.OutputPath).Length:0,guess=Exporter.EstimateBytes(e.Project,o);
            bool ok=err==null&&got!=null&&(o.SoundOnly?!got.HasVideo&&got.HasAudio:got.HasVideo&&got.VideoCodec==codec&&got.HasAudio);
            Check($"export {name}",ok,err!=null?err.Split('\n').Last():got==null?"unreadable":$"{got.VideoCodec} {size/1e6:0.00} MB, estimate {guess/1e6:0.00} MB");
        }
        // Fast copy: cut a camera-like clip (keyframe every 0.5 s) into two pieces with the middle taken out.
        var gop=Path.Combine(dir,"gop.mp4");
        Make("-f","lavfi","-i","testsrc2=s=1280x720:r=30:d=6","-f","lavfi","-i","sine=f=330:d=6","-c:v","libx264","-g","15","-pix_fmt","yuv420p","-c:a","aac","-shortest",gop);
        var g=MediaInfo.Probe(gop)!;
        var ce=new Editor();ce.SetResolution(1280,720,30);
        ce.AddToTimeline(g,"V1",0);
        ce.SetPlayhead(2);ce.Select([]);ce.SplitAtPlayhead();
        ce.SetPlayhead(4);ce.Select([]);ce.SplitAtPlayhead();
        ce.Select(ce.Project.Clips.Where(c=>Math.Abs(c.Start-2)<1e-6).Select(c=>c.Id).ToList(),false);
        ce.DeleteSelected(ripple:true);
        var blocker=Exporter.CopyBlocker(ce.Project);
        Check("fast copy is offered for untouched cuts",blocker==null,blocker??"");
        var co=new ExportOptions{Format="copy",CopyExtension=".mp4",OutputPath=Path.Combine(dir,"fastcopy.mp4")};
        var sw=Stopwatch.StartNew();
        var cerr=Exporter.Run(ce.Project,co,_=>{},default).Result;
        var cp=cerr==null?MediaInfo.Probe(co.OutputPath):null;
        Check("fast copy joins the cuts without re-encoding",cp is {VideoCodec:"h264",HasAudio:true}&&Math.Abs(cp.Duration-4)<0.6,
            cerr?.Split((char)10).Last()??$"{cp?.Duration:0.00} s (edit is 4.00 s), {sw.Elapsed.TotalSeconds:0.0} s to make");
        ce.Update(ce.Project.Clips.First(c=>c.Type=="video").Id,c=>c.Conversion="vlog709");
        Check("fast copy is refused for a graded clip",Exporter.CopyBlocker(ce.Project)=="a clip is graded");
        // Picture sequences: a folder of numbered frames, one per frame of the 6.5 s, 30 fps edit.
        foreach(var (fmt,ext) in new[]{("png",".png"),("tiff",".tif")}){
            var folder=Path.Combine(dir,"frames-"+fmt);
            if(Directory.Exists(folder))Directory.Delete(folder,true);
            Directory.CreateDirectory(folder);
            var o=new ExportOptions{Format=fmt,OutputPath=Path.Combine(folder,"shot_%05d"+ext)};
            var err=Exporter.Run(e.Project,o,_=>{},default).Result;
            var frames=Directory.GetFiles(folder,"*"+ext);
            var firstFrame=frames.Length>0?MediaInfo.Probe(frames.Order().First()):null;
            Check($"export {fmt.ToUpperInvariant()} sequence",err==null&&Math.Abs(frames.Length-195)<=1&&firstFrame is {Width:1280,Height:720},
                err?.Split('\n').Last()??$"{frames.Length} frames, first {firstFrame?.Width}x{firstFrame?.Height}");
        }
    }

    static void ProjectOperations(){
        var e=new Editor();
        var media=new MediaItem{Id="m1",Path=@"C:\clip.mov",Name="clip.mov",Kind="video",HasVideo=true,HasAudio=true,Duration=10,Width=3840,Height=2160,Fps=59.94};
        var made=e.AddToTimeline(media,"V1",0);
        Check("adding a clip makes linked video and audio",made.Count==2&&made[0].LinkId!=null&&made[0].LinkId==made[1].LinkId&&made[1].TrackId=="A1");
        e.SetPlayhead(4);
        e.Select([]);
        Check("split at playhead splits both linked clips",e.SplitAtPlayhead()&&e.Project.Clips.Count==4);
        var right=e.Project.Clips.Where(c=>c.Start==4).ToList();
        Check("right halves start at the cut, source moves on",right.Count==2&&right.All(c=>Math.Abs(c.SourceIn-4)<1e-9&&Math.Abs(c.Duration-6)<1e-9));
        Check("right halves are linked to each other, not the left",right[0].LinkId!=null&&right[0].LinkId==right[1].LinkId&&right[0].LinkId!=made[0].LinkId);
        e.Select([made[0].Id]);
        e.DeleteSelected(ripple:true);
        Check("ripple delete closes the gap on both tracks",e.Project.Clips.Count==2&&e.Project.Clips.All(c=>c.Start==0));
        e.Undo();
        Check("undo brings the deleted clips back",e.Project.Clips.Count==4);
        e.Redo();
        Check("redo removes them again",e.Project.Clips.Count==2);
        var v=e.Project.Clips.First(c=>c.Type=="video");
        e.Update(v.Id,c=>c.Speed=2,history:true);
        Check("speed 2x halves the clip and its partner",e.Project.Clips.All(c=>Math.Abs(c.Duration-3)<1e-9&&c.Speed==2));
        e.Select([v.Id]);e.Unlink();
        Check("unlink clears the link on the selection",e.Project.Clips.All(c=>c.LinkId==null));
        var title=e.AddTitle(1);
        Check("a title goes on V2 for 4 seconds",title.TrackId=="V2"&&title.Duration==4&&title.Text!=null);
        var json=e.Save();
        var back=Editor.Parse(json)!;
        Check("project survives a save and load",back.Clips.Count==e.Project.Clips.Count&&back.Media.Count==1&&json.Contains("\"sourceIn\""));
        Check("timecode",Editor.Timecode(3661.5,30)=="01:01:01:15",Editor.Timecode(3661.5,30));
        // Range export: a 10 s clip from 2 s (source from 1 s, fades 1 s) cut to [4, 8) starts at 0, is 4 s long,
        // its source moves on by 2 s, and the cut ends lose their fades; a clip outside the range drops out.
        var r=new Editor();
        var long10=r.AddToTimeline(new MediaItem{Id="m2",Path=@"C:\b.mov",Name="b.mov",Kind="video",HasVideo=true,Duration=20},"V1",2)[0];
        r.Update(long10.Id,c=>{c.SourceIn=1;c.Duration=10;c.FadeIn=1;c.FadeOut=1;});
        r.AddTitle(15);
        var part=r.Project.Range(4,8);
        var cut=part.Clips.Single();
        Check("range cuts and shifts the clip",cut.Start==0&&Math.Abs(cut.Duration-4)<1e-9&&Math.Abs(cut.SourceIn-3)<1e-9&&cut.FadeIn==0&&cut.FadeOut==0,
            $"start {cut.Start} dur {cut.Duration} in {cut.SourceIn} fades {cut.FadeIn}/{cut.FadeOut}");
        Check("range leaves the original project alone",r.Project.Clips.Count==2&&r.Project.Clips[0].Duration==10);
    }
}
