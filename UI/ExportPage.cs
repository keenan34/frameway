using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Frameway.Edit;
using Brush=System.Windows.Media.Brush;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Orientation=System.Windows.Controls.Orientation;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using VerticalAlignment=System.Windows.VerticalAlignment;
using Path=System.IO.Path;

namespace Frameway.UI;

// The export page: presets, format, encoder (CPU or NVIDIA), quality or bitrate with one or two passes,
// speed, size, frame rate, sound and file, with the estimated file size beside it. Settings are kept
// for the next export in this session.
public partial class EditorView {
    ExportOptions? exportSettings;
    string? exportName;
    bool gpuChecked,gpuReady;
    TextBlock? sizeText,sizeNote,detailText;

    async void ShowExport(){
        if(Editor.Project.Clips.Count==0){Note("Add clips to the timeline first");return;}
        Playback.Pause();
        var p=Editor.Project;
        if(!gpuChecked){gpuChecked=true;gpuReady=await Exporter.GpuAvailable();}
        // NVIDIA encoding by default when this PC has it: several times faster than the CPU encoder.
        exportSettings??=new ExportOptions{Width=p.Width,Height=p.Height,Fps=p.Fps,Gpu=gpuReady};
        exportName??=string.Concat(p.Name.Split(Path.GetInvalidFileNameChars()));
        if(exportRange=="inout"&&!(p.MarkIn.HasValue||p.MarkOut.HasValue))exportRange="all";
        BuildExport();
        ExportFrame.Width=900;
        ExportLayer.Visibility=Visibility.Visible;
    }

    // ── Presets: a quick start; every setting stays adjustable afterwards. ──
    void ApplyPreset(string name){
        var o=exportSettings!;var p=Editor.Project;
        void Set(string f,int w,int h,double fps,double mbps,int crf,bool gpu=false,bool ten=false,string audio="",int kbps=192){
            o.Format=f;o.Width=w;o.Height=h;o.Fps=fps;o.Bitrate=mbps;o.Crf=crf;o.Gpu=gpu&&gpuReady;o.TenBit=ten;o.Audio=audio;o.AudioKbps=kbps;o.Passes=1;
        }
        switch(name){
            case "Sequence":Set("h264",p.Width,p.Height,p.Fps,0,18);o.Preset="fast";break;
            case "YouTube 4K":Set("h264",3840,2160,p.Fps,45,18,kbps:320);o.Passes=2;o.Preset="medium";break;
            case "Instagram Reel":Set("h264",1080,1920,30,12,18,kbps:256);o.Passes=2;o.Preset="medium";break;
            case "Instagram 4:5":Set("h264",1080,1350,30,10,18,kbps:256);o.Passes=2;o.Preset="medium";break;
            case "Small file":Set("hevc",1920,1080,p.Fps,0,24,kbps:128);o.Preset="medium";break;
            case "Archive ProRes":Set("prores",p.Width,p.Height,p.Fps,0,18);o.Prores=3;break;
            case "Fast (GPU)":Set("hevc",p.Width,p.Height,p.Fps,0,20,gpu:true);o.Preset="fast";break;
        }
        BuildExport();
    }

    void BuildExport(){
        var o=exportSettings!;var p=Editor.Project;
        ExportCard.Children.Clear();
        var title=Label("Export",22,"TextPrimary",true);title.SetResourceReference(TextBlock.FontFamilyProperty,"FontDisplay");
        ExportCard.Children.Add(title);
        var sub=Label($"{p.Name}  ·  {Editor.Timecode(Editor.TotalDuration,p.Fps>0?p.Fps:30)} long",12,"TextTertiary");sub.Margin=new Thickness(0,2,0,14);
        ExportCard.Children.Add(sub);

        var columns=new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(24)});
        columns.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(270)});
        var form=new StackPanel();
        columns.Children.Add(new ScrollViewer{Content=form,MaxHeight=560,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Focusable=false,Padding=new Thickness(0,0,10,0)});

        // Presets
        Head(form,"Start from");
        var presets=new WrapPanel{Margin=new Thickness(0,0,0,4)};
        foreach(var preset in new[]{"Sequence","YouTube 4K","Instagram Reel","Instagram 4:5","Small file","Archive ProRes"}.Concat(gpuReady?["Fast (GPU)"]:Array.Empty<string>())){
            var b=new Button{Content=preset,Height=28,Padding=new Thickness(12,0,12,0),Margin=new Thickness(0,0,6,6)};
            b.SetResourceReference(StyleProperty,"Standard");
            b.Click+=(_,_)=>ApplyPreset(preset);
            presets.Children.Add(b);
        }
        form.Children.Add(presets);

        // Range
        Head(form,"What to export");
        bool marked=p.MarkIn.HasValue||p.MarkOut.HasValue;
        var (ri,ro)=MarkRange();
        Row(form,"Range",Pick(RangeName(exportRange),new (string,Action,bool)[]{
            ("Whole timeline",()=>exportRange="all",exportRange=="all"),
            (marked?$"In to Out  ·  {Editor.Timecode(ri,p.Fps)} – {Editor.Timecode(ro,p.Fps)}":"In to Out  ·  set points with I and O first",()=>{if(marked)exportRange="inout";},exportRange=="inout"),
            ($"Each clip as its own file  ·  {ClipRanges().Count} files",()=>exportRange="clips",exportRange=="clips")}));

        // Video
        Head(form,o.SoundOnly?"Format":"Video");
        // Fast copy only when every job qualifies (the range or each clip may qualify when the whole timeline doesn't).
        var blocker=Jobs("x").Select(j=>Exporter.CopyBlocker(j.seq)).FirstOrDefault(b=>b!=null);
        if(o.Format=="copy"&&blocker!=null)o.Format="h264";
        var formats=new List<(string,Action,bool)>{(blocker==null?"Match source  ·  fast copy, no re-encoding":"Match source  ·  not available: "+blocker,
            ()=>{if(blocker==null){o.Format="copy";o.Audio="";}},o.Format=="copy")};
        formats.AddRange(new[]{"h264","hevc","prores","dnxhr","vp9","png","tiff","wav","mp3","stems"}.Select(f=>(FormatName(f),(Action)(()=>{o.Format=f;if(f is not ("h264" or "hevc"))o.Gpu=false;o.Audio="";}),o.Format==f)));
        Row(form,"Format",Pick(FormatName(o.Format),formats));
        if(o.Format=="copy"){
            o.CopyExtension=Exporter.CopySourceExtension(Jobs("x")[0].seq)??".mov";
            var note=Label("The cuts are copied as they are: no quality loss, done in seconds. Each cut starts on the source's keyframe before your in point, so it may begin a few frames early.",11,"TextTertiary");
            note.Margin=new Thickness(96,0,0,8);form.Children.Add(note);
        }
        if(!o.SoundOnly&&o.Format!="copy"){
            if(o.Format is "h264" or "hevc")
                Row(form,"Encoder",Pick(o.Gpu?"NVIDIA GPU (NVENC)":"CPU",new (string,Action,bool)[]{
                    ("CPU  ·  best quality for the size",()=>o.Gpu=false,!o.Gpu),
                }.Concat(gpuReady?[("NVIDIA GPU (NVENC)  ·  much faster",()=>o.Gpu=true,o.Gpu)]:Array.Empty<(string,Action,bool)>())));
            if(o.Format is "hevc" or "vp9")
                Row(form,"Bit depth",Pick(o.TenBit?"10-bit":"8-bit",[("8-bit  ·  plays everywhere",()=>o.TenBit=false,!o.TenBit),("10-bit  ·  smoother gradients for log and graded footage",()=>o.TenBit=true,o.TenBit)]));
            if(o.Format=="prores")
                Row(form,"Profile",Pick(ProresName(o.Prores),Enumerable.Range(0,4).Select(k=>(ProresName(k),(Action)(()=>o.Prores=k),o.Prores==k))));
            if(o.Format=="dnxhr")
                Row(form,"Profile",Pick(DnxName(o.Dnx),Enumerable.Range(0,5).Select(k=>(DnxName(k),(Action)(()=>o.Dnx=k),o.Dnx==k))));
            if(o.Frames){
                var note=Label("A folder of numbered pictures, one per frame, with no sound. "+(o.Format=="tiff"?"16-bit TIFF keeps full color precision for grading or VFX.":"8-bit PNG, lossless."),11,"TextTertiary");
                note.Margin=new Thickness(96,0,0,8);form.Children.Add(note);
            }
            if(o.Format is "h264" or "hevc" or "vp9"){
                Row(form,"Rate control",Pick(o.Bitrate>0?"Target bitrate":"Constant quality",[
                    ("Constant quality  ·  size follows the footage",()=>o.Bitrate=0,o.Bitrate==0),
                    ("Target bitrate  ·  you choose the size",()=>{if(o.Bitrate<=0)o.Bitrate=SuggestedBitrate(o);},o.Bitrate>0)]));
                if(o.Bitrate>0){
                    Slide(form,"Bitrate",o.Bitrate,1,150,v=>$"{v:0} Mbps",v=>o.Bitrate=v,1);
                    bool two=o.Format!="prores";
                    if(two)Row(form,"Passes",Pick(o.Passes>1?(o.Gpu?"Multipass":"2 passes"):"1 pass",[
                        ("1 pass  ·  faster",()=>o.Passes=1,o.Passes<=1),
                        (o.Gpu?"Multipass  ·  NVENC looks ahead in one run":"2 passes  ·  best use of the bitrate, takes about twice as long",()=>o.Passes=2,o.Passes>1)]));
                }else Slide(form,"Quality",35-o.Crf,0,23,v=>QualityName(35-(int)Math.Round(v)),v=>o.Crf=35-(int)Math.Round(v),1);
                Row(form,"Speed",Pick(SpeedName(o.Preset),new[]{"veryfast","fast","medium","slow"}.Select(sp=>(SpeedName(sp),(Action)(()=>o.Preset=sp),o.Preset==sp))));
            }
            Row(form,"Processing",Pick(o.GpuProcess?"GPU (Vulkan)":"CPU",[
                ("CPU  ·  as fast on a strong processor (measured on this PC)",()=>o.GpuProcess=false,!o.GpuProcess),
                ("GPU (Vulkan)  ·  resize and color on the graphics card, GPU decoding where possible",()=>o.GpuProcess=true,o.GpuProcess)]));
            var sizes=new List<(int w,int h,string name)>{(p.Width,p.Height,"Sequence"),(3840,2160,"4K UHD"),(2560,1440,"1440p"),(1920,1080,"1080p"),(1280,720,"720p"),(1080,1920,"Vertical 1080×1920"),(1080,1350,"4:5 1080×1350"),(1080,1080,"Square 1080")};
            if(!sizes.Skip(1).Any(s=>s.w==o.Width&&s.h==o.Height)&&!(o.Width==p.Width&&o.Height==p.Height))sizes.Add((o.Width,o.Height,"Custom"));
            Row(form,"Size",Pick($"{o.Width} × {o.Height}",sizes.Select(s=>($"{s.name}  ·  {s.w} × {s.h}",(Action)(()=>{o.Width=s.w;o.Height=s.h;}),o.Width==s.w&&o.Height==s.h))));
            Row(form,"Frame rate",Pick($"{Fps(o.Fps)} fps",new[]{p.Fps,23.976,24,25,29.97,30,50,59.94,60}.Distinct().Select(f=>($"{Fps(f)} fps"+(f==p.Fps?"  (sequence)":""),(Action)(()=>o.Fps=f),Math.Abs(o.Fps-f)<0.001))));
        }

        // Sound
        if(o.Format!="copy")Head(form,"Sound");
        var codecs=o.Format switch{
            "prores" or "dnxhr"=>new[]{"pcm","aac","none"},"vp9"=>new[]{"opus","none"},"wav" or "stems"=>new[]{"pcm"},"mp3"=>new[]{"mp3"},"png" or "tiff"=>new[]{"none"},_=>new[]{"aac","none"}};
        if(o.Format=="copy"){}
        else if(o.Format=="stems"){var sn=Label("One 24-bit WAV per sound track ("+string.Join(", ",StemTracks().Select(t=>t.Name))+"), each with its own volume, pan and fades.",11,"TextTertiary");sn.Margin=new Thickness(96,0,0,8);form.Children.Add(sn);}
        else Row(form,"Codec",Pick(AudioName(o.AudioCodec),codecs.Select(c=>(AudioName(c),(Action)(()=>o.Audio=c),o.AudioCodec==c))));
        if(o.Format!="copy"&&o.AudioCodec is "aac" or "opus" or "mp3")
            Row(form,"Bitrate",Pick($"{o.AudioKbps} kbps",new[]{128,192,256,320}.Select(k=>($"{k} kbps"+(k==192?"  (default)":""),(Action)(()=>o.AudioKbps=k),o.AudioKbps==k))));

        // File
        Head(form,"File");
        var name=new TextBox{Text=exportName,Height=30,Padding=new Thickness(8,5,8,5),FontSize=13,
            Background=new SolidColorBrush(Color.FromArgb(0x14,255,255,255)),Foreground=Brushes.White,CaretBrush=Brushes.White,
            BorderBrush=new SolidColorBrush(Color.FromArgb(0x24,255,255,255))};
        name.TextChanged+=(_,_)=>exportName=name.Text;
        var ext=Label(o.Extension,13,"TextTertiary");ext.Margin=new Thickness(8,0,0,0);
        var nameRow=new DockPanel();DockPanel.SetDock(ext,Dock.Right);nameRow.Children.Add(ext);nameRow.Children.Add(name);
        Row(form,"Name",nameRow);
        var folder=Label(exportFolder,12,"TextPrimary");folder.TextTrimming=TextTrimming.CharacterEllipsis;folder.TextWrapping=TextWrapping.NoWrap;
        var browse=new Button{Content="Browse…",Height=28,Padding=new Thickness(12,0,12,0),Margin=new Thickness(8,0,0,0)};browse.SetResourceReference(StyleProperty,"Standard");
        browse.Click+=(_,_)=>{
            using var d=new System.Windows.Forms.FolderBrowserDialog{SelectedPath=Directory.Exists(exportFolder)?exportFolder:""};
            if(Ask?.Invoke(d)==true){exportFolder=d.SelectedPath;folder.Text=exportFolder;}
        };
        var where=new DockPanel();DockPanel.SetDock(browse,Dock.Right);where.Children.Add(browse);where.Children.Add(folder);
        Row(form,"Folder",where);

        // Summary
        var summary=new Border{CornerRadius=new CornerRadius(8),Padding=new Thickness(18,16,18,16),Background=new SolidColorBrush(Color.FromArgb(0x10,255,255,255)),VerticalAlignment=VerticalAlignment.Top};
        Grid.SetColumn(summary,2);
        var side=new StackPanel();summary.Child=side;
        side.Children.Add(Label("ESTIMATED SIZE",11,"TextTertiary",true));
        sizeText=Label("",30,"TextPrimary",true);sizeText.SetResourceReference(TextBlock.FontFamilyProperty,"FontDisplay");sizeText.Margin=new Thickness(0,2,0,0);
        side.Children.Add(sizeText);
        sizeNote=Label("",11,"TextTertiary");side.Children.Add(sizeNote);
        detailText=Label("",12,"TextSecondary");detailText.Margin=new Thickness(0,14,0,0);detailText.LineHeight=20;
        side.Children.Add(detailText);
        var render=new Button{Content="Render",Height=36,Margin=new Thickness(0,16,0,0),HorizontalAlignment=HorizontalAlignment.Stretch};render.SetResourceReference(StyleProperty,"AccentButton");
        var queueIt=new Button{Content="Add to queue",Height=32,Margin=new Thickness(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Stretch};queueIt.SetResourceReference(StyleProperty,"Standard");
        var close=new Button{Content="Close",Height=32,Margin=new Thickness(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Stretch};close.SetResourceReference(StyleProperty,"Standard");
        Hint.SetText(queueIt,"Line up several exports (different formats, ranges or settings); they run one after another");
        side.Children.Add(render);side.Children.Add(queueIt);side.Children.Add(close);
        queueList=new StackPanel{Margin=new Thickness(0,16,0,0)};
        side.Children.Add(queueList);
        columns.Children.Add(summary);
        ExportCard.Children.Add(columns);
        UpdateSummary();
        ShowQueue();
        close.Click+=(_,_)=>HideExport();
        render.Click+=(_,_)=>{if(Enqueue())RunQueue();};
        queueIt.Click+=(_,_)=>{if(Enqueue())Note("Added to the export queue");};
    }

    // ── Ranges ──
    string exportRange="all";
    static string RangeName(string r)=>r switch{"inout"=>"In to Out","clips"=>"Each clip as its own file",_=>"Whole timeline"};
    (double from,double to) MarkRange(){
        var p=Editor.Project;double total=Editor.TotalDuration;
        double a=Math.Clamp(p.MarkIn??0,0,total),b=Math.Clamp(p.MarkOut??total,0,total);
        return a<b?(a,b):(0,total);
    }
    // Every picture clip (V1 and V2, titles left out) in timeline order, as its own range.
    List<(double from,double to,string name)> ClipRanges()=>Editor.Project.Clips.Where(c=>c.Type is "video" or "image")
        .OrderBy(c=>c.Start).Select(c=>(c.Start,c.End,Path.GetFileNameWithoutExtension(c.Name))).ToList();
    // What the current settings would render: (project to render, file name without extension).
    List<(Sequence seq,string file)> Jobs(string baseName){
        var p=Editor.Project;
        List<(Sequence seq,string file)> jobs;
        if(exportRange=="inout"){var (a,b)=MarkRange();jobs=[(p.Range(a,b),baseName)];}
        else if(exportRange=="clips")jobs=ClipRanges().Select((r,i)=>(p.Range(r.from,r.to),$"{baseName}_{i+1:00}")).ToList();
        else jobs=[(p,baseName)];
        if(exportSettings?.Format=="stems"){
            // Each sound track alone: the others muted, solo cleared.
            var tracks=StemTracks().Select(t=>t.Id).ToList();
            jobs=jobs.SelectMany(j=>tracks.Select(id=>{
                var copy=j.seq.Range(0,Math.Max(0.001,Exporter.TotalDuration(j.seq)));
                foreach(var t in copy.Tracks.Where(t=>t.Type=="audio")){t.Muted=t.Id!=id;t.Solo=false;}
                return (copy,$"{j.file}_{id}");
            })).ToList();
        }
        return jobs;
    }

    // ── Render queue: jobs run one at a time in the background, even with this page closed. ──
    sealed class ExportJob {
        public required string Path;public required Sequence Seq;public required ExportOptions Options;
        public string State="Waiting";public int Progress;public bool Done,Failed;public double Bytes;
    }
    readonly List<ExportJob> exportQueue=[];
    StackPanel? queueList;
    bool queueRunning;
    bool Enqueue(){
        var o=exportSettings!;
        var file=(exportName??"").Trim();
        if(file==""){Note("Give the file a name");return false;}
        if(file.EndsWith(o.Extension,StringComparison.OrdinalIgnoreCase))file=file[..^o.Extension.Length];
        try{Directory.CreateDirectory(exportFolder);}catch(Exception ex){Note("Can't use that folder: "+ex.Message);return false;}
        foreach(var (seq,name) in Jobs(file)){
            var copy=System.Text.Json.JsonSerializer.Deserialize<ExportOptions>(System.Text.Json.JsonSerializer.Serialize(o))!;
            if(o.Frames){
                // A folder named after the export, holding name_00001.png and so on.
                var dir=Path.Combine(exportFolder,name);
                try{Directory.CreateDirectory(dir);}catch(Exception ex){Note("Can't make the folder: "+ex.Message);return false;}
                copy.OutputPath=Path.Combine(dir,name+"_%05d"+o.Extension);
            }else copy.OutputPath=Path.Combine(exportFolder,name+o.Extension);
            exportQueue.Add(new ExportJob{Path=copy.OutputPath,Seq=seq,Options=copy});
        }
        ShowQueue();
        return true;
    }
    async void RunQueue(){
        if(queueRunning)return;
        queueRunning=true;exporting=true;
        while(exportQueue.FirstOrDefault(j=>!j.Done&&!j.Failed) is {} job){
            exportStop=new();
            job.State=Exporter.TwoPass(job.Options)?"Pass 1 of 2":"Rendering";
            var watch=Stopwatch.StartNew();
            string? error;
            try{
                error=await Exporter.Run(job.Seq,job.Options,pct=>Dispatcher.Invoke(()=>{
                    job.Progress=pct;
                    double left=pct>2?watch.Elapsed.TotalSeconds*(100-pct)/pct:0;
                    string pass=Exporter.TwoPass(job.Options)?(pct<50?"Pass 1 of 2  ·  ":"Pass 2 of 2  ·  "):"";
                    job.State=$"{pass}{pct}%"+(left>1?$"  ·  {(left>=60?$"{left/60:0} min":$"{left:0} s")} left":"");
                    ShowQueue();
                }),exportStop.Token);
            }catch(OperationCanceledException){error="Stopped";}
            if(error==null){job.Done=true;job.Bytes=File.Exists(job.Path)?new FileInfo(job.Path).Length:0;job.State=$"Done  ·  {Bytes(job.Bytes)}  ·  {watch.Elapsed.TotalSeconds:0} s";}
            else{job.Failed=true;job.State=error=="Stopped"?"Stopped":"Failed: "+error.Split('\n').Last().Trim();try{if(error=="Stopped"&&File.Exists(job.Path))File.Delete(job.Path);}catch{}}
            ShowQueue();
        }
        queueRunning=false;exporting=false;
        int done=exportQueue.Count(j=>j.Done);
        Note(done==1?"Export finished":$"{done} exports finished");
        ShowQueue();
    }
    void ShowQueue(){
        // Progress also shows in the top bar, so it can be followed with the export page closed.
        var running=exportQueue.FirstOrDefault(j=>!j.Done&&!j.Failed&&j.Progress>0);
        if(running!=null){
            int index=exportQueue.IndexOf(running)+1;
            Saved.Text=$"Exporting {index} of {exportQueue.Count}  ·  {running.Progress}%";
        }
        if(queueList==null)return;
        queueList.Children.Clear();
        if(exportQueue.Count==0)return;
        var head=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var clear=new Button{Content="Clear finished",Height=24,Padding=new Thickness(8,0,8,0),FontSize=11};clear.SetResourceReference(StyleProperty,"Standard");
        clear.Click+=(_,_)=>{exportQueue.RemoveAll(j=>j.Done||j.Failed);ShowQueue();};
        DockPanel.SetDock(clear,Dock.Right);head.Children.Add(clear);
        head.Children.Add(Label($"QUEUE  ·  {exportQueue.Count}",11,"TextTertiary",true));
        queueList.Children.Add(head);
        foreach(var job in exportQueue){
            var row=new DockPanel{Margin=new Thickness(0,0,0,8)};
            var act=new Button{Height=24,Width=28,Padding=new Thickness(0),FontSize=11};act.SetResourceReference(StyleProperty,"Standard");
            if(job.Done){act.Content="\uE838";Hint.SetText(act,"Show in folder");act.Click+=(_,_)=>Process.Start(new ProcessStartInfo("explorer.exe",$"/select,\"{job.Path}\""){UseShellExecute=true});}
            else if(job.Failed){act.Content="\uE711";Hint.SetText(act,"Remove");act.Click+=(_,_)=>{exportQueue.Remove(job);ShowQueue();};}
            else if(job.Progress>0||job.State.Contains("Pass")||job.State.Contains('%')){act.Content="\uE71A";Hint.SetText(act,"Stop this export");act.Click+=(_,_)=>exportStop?.Cancel();}
            else{act.Content="\uE711";Hint.SetText(act,"Remove from the queue");act.Click+=(_,_)=>{exportQueue.Remove(job);ShowQueue();};}
            act.SetResourceReference(System.Windows.Controls.Control.FontFamilyProperty,"FontIcons");
            DockPanel.SetDock(act,Dock.Right);row.Children.Add(act);
            var text=new StackPanel{Margin=new Thickness(0,0,8,0)};
            var n=Label(Path.GetFileName(job.Path),12,"TextPrimary");n.TextWrapping=TextWrapping.NoWrap;n.TextTrimming=TextTrimming.CharacterEllipsis;
            text.Children.Add(n);
            text.Children.Add(Label(job.State,11,job.Failed?"TextSecondary":"TextTertiary"));
            if(!job.Done&&!job.Failed&&job.Progress>0){
                var rail=new Border{Height=4,CornerRadius=new CornerRadius(2),Margin=new Thickness(0,4,0,0),Background=new SolidColorBrush(Color.FromArgb(0x1E,255,255,255))};
                var fill=new Border{CornerRadius=new CornerRadius(2),HorizontalAlignment=HorizontalAlignment.Left,Width=Math.Max(0,180*job.Progress/100.0)};
                fill.SetResourceReference(Border.BackgroundProperty,"Accent");rail.Child=fill;text.Children.Add(rail);
            }
            row.Children.Add(text);
            queueList.Children.Add(row);
        }
    }

    void UpdateSummary(){
        var o=exportSettings!;
        if(sizeText==null||sizeNote==null||detailText==null)return;
        double bytes=Jobs("x").Sum(j=>o.Format=="copy"?Exporter.CopyBytes(j.seq):Exporter.EstimateBytes(j.seq,o));
        bool exact=o.SoundOnly||o.Bitrate>0||o.Format is "prores" or "copy";
        sizeText.Text=(exact?"":"≈ ")+Bytes(bytes);
        sizeNote.Text=o.Format=="copy"?"the source footage's own size":o.SoundOnly||o.Bitrate>0?"from the bitrate and length":o.Format=="prores"?"ProRes data rate; flat footage comes out smaller":"rough guess: in quality mode the size follows the footage's detail and motion";
        var lines=new List<string>{FormatName(o.Format)};
        if(o.Format=="copy")lines.Add("Copied as recorded, no re-encoding");
        else if(!o.SoundOnly){
            lines.Add($"{o.Width} × {o.Height}  ·  {Fps(o.Fps)} fps");
            if(o.Format=="prores")lines.Add(ProresName(o.Prores));
            else{
                lines.Add((o.Gpu?"NVIDIA GPU":"CPU")+((o.Format is "hevc" or "vp9")&&o.TenBit?"  ·  10-bit":"  ·  8-bit"));
                lines.Add(o.Bitrate>0?$"{o.Bitrate:0} Mbps"+(Exporter.TwoPass(o)?"  ·  2 passes":o.Passes>1&&o.Gpu?"  ·  multipass":""):QualityName(o.Crf));
            }
        }
        if(o.Format!="copy")lines.Add("Sound: "+AudioName(o.AudioCodec)+(o.AudioCodec is "aac" or "opus" or "mp3"?$" {o.AudioKbps} kbps":""));
        var jobs=Jobs("x");
        lines.Add(jobs.Count>1?$"{jobs.Count} files  ·  {jobs.Sum(j=>Exporter.TotalDuration(j.seq)):0.0} s in all":$"{Exporter.TotalDuration(jobs[0].seq):0.0} s");
        detailText.Text=string.Join("\n",lines);
    }

    // ── Pieces ──
    void Head(StackPanel to,string text){var t=Label(text.ToUpperInvariant(),11,"TextTertiary",true);t.Margin=new Thickness(0,to.Children.Count==0?0:14,0,8);to.Children.Add(t);}
    void Row(StackPanel to,string label,FrameworkElement control){to.Children.Add(Field(label,control));}
    // A button with the current choice; picking another rebuilds the page (options depend on each other).
    FrameworkElement Pick(string current,IEnumerable<(string text,Action act,bool on)> options){
        var list=options.ToList();
        var b=new Button{Height=30,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,0,10,0)};
        b.SetResourceReference(StyleProperty,"Standard");
        b.Content=current+"   ▾";
        b.Click+=(_,_)=>{
            var m=new Flyout();
            foreach(var (text,act,on) in list)m.Item(text,()=>{act();BuildExport();},on);
            m.Open(b,()=>{});
        };
        return b;
    }
    void Slide(StackPanel to,string label,double value,double min,double max,Func<double,string> show,Action<double> set,double step){
        var row=new Grid{Height=32,Margin=new Thickness(0,0,0,8)};
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(96)});
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(150)});
        row.Children.Add(Label(label));
        var bar=new Scrubber{Height=26,Value=(value-min)/(max-min),WheelStep=step/(max-min)};
        bar.SetResourceReference(Scrubber.FillProperty,"Accent");
        var text=Label(show(value),12,"TextPrimary");text.HorizontalAlignment=HorizontalAlignment.Right;
        Grid.SetColumn(bar,1);Grid.SetColumn(text,2);
        row.Children.Add(bar);row.Children.Add(text);
        bar.Moved+=(f,_)=>{double v=Math.Round((min+f*(max-min))/step)*step;text.Text=show(v);set(v);UpdateSummary();};
        to.Children.Add(row);
    }
    double SuggestedBitrate(ExportOptions o){
        double px=(double)o.Width*o.Height*(o.Fps>0?o.Fps:30);
        double mbps=px/(1920*1080*30.0)*(o.Format=="hevc"?8:o.Format=="vp9"?9:14);
        return Math.Clamp(Math.Round(mbps),2,150);
    }
    static string FormatName(string f)=>f switch{
        "copy"=>"Match source  ·  fast copy",
        "hevc"=>"MP4  ·  H.265 (HEVC)","prores"=>"MOV  ·  Apple ProRes","dnxhr"=>"MOV  ·  Avid DNxHR","vp9"=>"WebM  ·  VP9",
        "png"=>"PNG sequence  ·  8-bit","tiff"=>"TIFF sequence  ·  16-bit","wav"=>"WAV  ·  sound only","mp3"=>"MP3  ·  sound only",
        "stems"=>"Sound stems  ·  a WAV per track",_=>"MP4  ·  H.264"};
    static string DnxName(int k)=>k switch{0=>"DNxHR LB  ·  offline",1=>"DNxHR SQ",2=>"DNxHR HQ",3=>"DNxHR HQX  ·  10-bit",_=>"DNxHR 444  ·  10-bit"};
    List<Edit.Track> StemTracks()=>Editor.Project.Tracks.Where(t=>t.Type=="audio"&&Editor.Project.Clips.Any(c=>c.TrackId==t.Id&&c.Type=="audio")).ToList();
    static string ProresName(int k)=>k switch{0=>"ProRes 422 Proxy",1=>"ProRes 422 LT",2=>"ProRes 422",_=>"ProRes 422 HQ"};
    static string SpeedName(string p)=>p switch{"veryfast"=>"Very fast","fast"=>"Fast","medium"=>"Medium  ·  smaller file",_=>"Slow  ·  smallest file"};
    static string AudioName(string c)=>c switch{"pcm"=>"PCM (uncompressed)","opus"=>"Opus","mp3"=>"MP3","none"=>"No sound",_=>"AAC"};
    static string QualityName(int crf)=>(crf<=14?"Visually lossless":crf<=18?"High":crf<=22?"Good":crf<=26?"Medium":"Small")+$"  (CRF {crf})";
    static string Bytes(double b)=>b>=1e9?$"{b/1e9:0.00} GB":b>=1e6?$"{b/1e6:0} MB":$"{b/1e3:0} KB";
}
