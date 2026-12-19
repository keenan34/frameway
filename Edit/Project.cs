using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frameway.Edit;

// The editor's sequence, ported from CutLite (public/js/state.js). Field names match CutLite's JSON so
// projects keep the same shape; Frameway adds "media" (the files a project uses) and "lut" (a .cube path).
public sealed class Sequence {
    public string Name{get;set;}="Untitled Sequence";
    public int Width{get;set;}=1920;
    public int Height{get;set;}=1080;
    public double Fps{get;set;}=30;
    public double MasterVolumeDb{get;set;}
    public bool MasterMuted{get;set;}
    public List<Track> Tracks{get;set;}=[
        new(){Id="V2",Name="V2",Type="video"},
        new(){Id="V1",Name="V1",Type="video"},
        new(){Id="A1",Name="A1",Type="audio"},
        new(){Id="A2",Name="A2",Type="audio"}];
    public List<Clip> Clips{get;set;}=[];
    public List<MediaItem> Media{get;set;}=[];
    // In and Out points for exporting part of the timeline (seconds; null = not set).
    public double? MarkIn{get;set;}
    public double? MarkOut{get;set;}
    [JsonExtensionData] public Dictionary<string,JsonElement>? Extra{get;set;}

    // A copy holding only [from, to): clips are cut to the range and moved so the range starts at 0,
    // with their source points, fades and links adjusted, exactly as a split at both ends would.
    public Sequence Range(double from,double to){
        var copy=JsonSerializer.Deserialize<Sequence>(JsonSerializer.Serialize(this,Editor.Json),Editor.Json)!;
        copy.MarkIn=copy.MarkOut=null;
        var kept=new List<Clip>();
        foreach(var c in copy.Clips){
            double s=Math.Max(c.Start,from),e=Math.Min(c.End,to);
            if(e-s<0.001)continue;
            double speed=c.Speed==0?1:c.Speed;
            if(s>c.Start){c.SourceIn+=(s-c.Start)*speed;c.FadeIn=0;c.DissolveIn=0;}
            if(e<c.End){c.FadeOut=0;c.DissolveOut=0;}
            c.Start=s-from;c.Duration=e-s;
            c.FadeIn=Math.Min(c.FadeIn,c.Duration);c.FadeOut=Math.Min(c.FadeOut,c.Duration);
            kept.Add(c);
        }
        copy.Clips=kept;
        return copy;
    }
}
public sealed class Track {
    public string Id{get;set;}="";
    public string Name{get;set;}="";
    public string Type{get;set;}="video";
    public bool Visible{get;set;}=true;
    public bool Locked{get;set;}
    public bool Muted{get;set;}
    public bool Solo{get;set;}
    public double VolumeDb{get;set;}
    public double Pan{get;set;}
    [JsonIgnore] public bool Video=>Type=="video";
}
public sealed class Clip {
    public string Id{get;set;}="";
    public string TrackId{get;set;}="";
    public string Type{get;set;}="video"; // video, image, audio or title
    public string Name{get;set;}="";
    public string? MediaId{get;set;}
    public string? LinkId{get;set;}
    public double Start{get;set;}
    public double Duration{get;set;}
    public double SourceIn{get;set;}
    public double SourceDuration{get;set;}
    public double Speed{get;set;}=1;
    public double Opacity{get;set;}=1;
    public double Scale{get;set;}=1;
    public double PosX{get;set;}
    public double PosY{get;set;}
    public Crop? Crop{get;set;}
    public double FadeIn{get;set;}
    public double FadeOut{get;set;}
    public double DissolveIn{get;set;}
    public double DissolveOut{get;set;}
    public bool Muted{get;set;}
    public double GainDb{get;set;}
    public TitleText? Text{get;set;}
    public string? Conversion{get;set;}
    public GradeSettings? Grade{get;set;}
    public string? LutId{get;set;}
    public string? Lut{get;set;}
    // Quarter turns clockwise (0, 90, 180, 270), on top of the file's own orientation.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int Rotation{get;set;}
    [JsonExtensionData] public Dictionary<string,JsonElement>? Extra{get;set;}
    [JsonIgnore] public double End=>Start+Duration;
    [JsonIgnore] public bool Visual=>Type is "video" or "image" or "title";
}
public sealed class Crop {public double Top{get;set;} public double Right{get;set;} public double Bottom{get;set;} public double Left{get;set;}}
public sealed class TitleText {
    public string Content{get;set;}="Lower Third Title";
    public string FontFamily{get;set;}="Segoe UI";
    public double FontSize{get;set;}=54;
    public string Color{get;set;}="#ffffff";
    public string Align{get;set;}="center";
    public bool BgEnabled{get;set;}=true;
    public string BgColor{get;set;}="#0f172a";
    public double BgOpacity{get;set;}=0.72;
}
// CutLite's primary correction (lib/color.js normalizeGrade): zero means untouched.
public sealed class GradeSettings {
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Exposure{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Contrast{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Highlights{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Shadows{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Temperature{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Tint{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Saturation{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Hue{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Red{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Green{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double Blue{get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public bool Filmic{get;set;}
    [JsonIgnore] public bool Empty=>Exposure==0&&Contrast==0&&Highlights==0&&Shadows==0&&Temperature==0&&Tint==0&&Saturation==0&&Hue==0&&Red==0&&Green==0&&Blue==0&&!Filmic;
}
// A file the project uses, as probed when it was added.
public sealed class MediaItem {
    public string Id{get;set;}="";
    public string Path{get;set;}="";
    public string Name{get;set;}="";
    public string Kind{get;set;}="video"; // video, audio or image
    public bool HasVideo{get;set;}
    public bool HasAudio{get;set;}
    public double Duration{get;set;}
    public int Width{get;set;}
    public int Height{get;set;}
    public double Fps{get;set;}
    public string VideoCodec{get;set;}="";
    public int Rotation{get;set;}
}

// The editing store: one sequence, selection, playhead and undo history (JSON snapshots, as in CutLite).
public sealed class Editor {
    public static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true,
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull};
    public Sequence Project{get;private set;}=new();
    public double Playhead{get;private set;}
    public readonly HashSet<string> Selected=[];
    public string Tool="select"; // select or razor
    public bool Snap=true;
    public double PxPerSec=70;
    readonly List<string> undo=[],redo=[];
    const int MaxHistory=100;
    // What changed: "project", "selection", "playhead", "tracks", "history" or "ui".
    public event Action<string>? Changed;
    public void Emit(string what)=>Changed?.Invoke(what);

    static int seq=1;
    public static string NewId(string prefix="id")=>$"{prefix}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}_{seq++:x}";
    public static double DbToGain(double db)=>db<=-59.5?0:Math.Pow(10,db/20);
    public static string Timecode(double seconds,double fps=30){
        int f=Math.Max(1,(int)Math.Round(fps));
        long total=(long)Math.Floor(Math.Max(0,seconds)*fps+0.0001);
        long secs=total/f;
        return $"{secs/3600:00}:{secs/60%60:00}:{secs%60:00}:{total%f:00}";
    }

    public bool CanUndo=>undo.Count>0;
    public bool CanRedo=>redo.Count>0;
    string Snapshot()=>JsonSerializer.Serialize(Project,Json);
    public void PushHistory(){
        undo.Add(Snapshot());
        if(undo.Count>MaxHistory)undo.RemoveAt(0);
        redo.Clear();
        Emit("history");
    }
    public void Undo(){
        if(undo.Count==0)return;
        redo.Add(Snapshot());
        Project=JsonSerializer.Deserialize<Sequence>(undo[^1],Json)!;undo.RemoveAt(undo.Count-1);
        PruneSelection();Emit("project");Emit("history");
    }
    public void Redo(){
        if(redo.Count==0)return;
        undo.Add(Snapshot());
        Project=JsonSerializer.Deserialize<Sequence>(redo[^1],Json)!;redo.RemoveAt(redo.Count-1);
        PruneSelection();Emit("project");Emit("history");
    }
    void PruneSelection(){
        Selected.RemoveWhere(id=>Clip(id)==null);
        Emit("selection");
    }

    public Clip? Clip(string? id)=>id==null?null:Project.Clips.Find(c=>c.Id==id);
    public Track? Track(string? id)=>id==null?null:Project.Tracks.Find(t=>t.Id==id);
    public MediaItem? Media(string? id)=>id==null?null:Project.Media.Find(m=>m.Id==id);
    public Clip? Primary=>Selected.Select(Clip).FirstOrDefault(c=>c!=null);
    public double TotalDuration=>Project.Clips.Count==0?0:Project.Clips.Max(c=>c.End);

    public void SetPlayhead(double seconds){Playhead=Math.Max(0,double.IsFinite(seconds)?seconds:0);Emit("playhead");}
    public void SetTool(string tool){Tool=tool;Emit("ui");}
    public void SetZoom(double pxPerSec){PxPerSec=Math.Clamp(pxPerSec,15,240);Emit("ui");}
    public void Select(IEnumerable<string> ids,bool linked=true){
        Selected.Clear();
        foreach(var id in ids){
            Selected.Add(id);
            if(linked&&Clip(id)?.LinkId is {} link)foreach(var other in Project.Clips)if(other.LinkId==link)Selected.Add(other.Id);
        }
        Emit("selection");
    }

    public void AddMedia(MediaItem item){
        if(Project.Media.Any(m=>m.Id==item.Id))return;
        Project.Media.Add(item);
    }
    // Drops a file on the timeline: video (or a photo) on a video track with its sound linked below, or sound alone.
    public List<Clip> AddToTimeline(MediaItem media,string? targetTrack,double startSec){
        AddMedia(media);
        PushHistory();
        double start=Math.Max(0,startSec);
        var made=new List<Clip>();
        if(media.HasVideo||media.Kind=="image"){
            var v=Track(targetTrack)?.Video==true?targetTrack!:"V1";
            var link=media.HasAudio?NewId("link"):null;
            made.Add(new Clip{Id=NewId("clip"),TrackId=v,Type=media.Kind=="image"?"image":"video",Name=media.Name,MediaId=media.Id,LinkId=link,
                Start=start,Duration=media.Duration,SourceDuration=media.Duration,Crop=new()});
            if(media.HasAudio)made.Add(new Clip{Id=NewId("clip"),TrackId=v=="V2"?"A2":"A1",Type="audio",Name=media.Name,MediaId=media.Id,LinkId=link,
                Start=start,Duration=media.Duration,SourceDuration=media.Duration});
        }else if(media.HasAudio){
            var a=Track(targetTrack)?.Type=="audio"?targetTrack!:"A1";
            made.Add(new Clip{Id=NewId("clip"),TrackId=a,Type="audio",Name=media.Name,MediaId=media.Id,Start=start,Duration=media.Duration,SourceDuration=media.Duration});
        }
        Project.Clips.AddRange(made);
        if(made.Count>0){Select(made.Select(c=>c.Id),false);Emit("project");}
        return made;
    }
    public Clip AddTitle(double startSec){
        PushHistory();
        var clip=new Clip{Id=NewId("title"),TrackId="V2",Type="title",Name="Title Overlay",Start=Math.Max(0,startSec),Duration=4,SourceDuration=60,
            PosY=32,FadeIn=0.3,FadeOut=0.3,Text=new()};
        Project.Clips.Add(clip);
        Select([clip.Id],false);Emit("project");
        return clip;
    }
    const double MinPart=0.08;
    public bool SplitAt(string clipId,double time,bool history=true){
        var clip=Clip(clipId);
        if(clip==null||Track(clip.TrackId)?.Locked==true)return false;
        if(time<=clip.Start+MinPart||time>=clip.End-MinPart)return false;
        var targets=clip.LinkId!=null?Project.Clips.Where(c=>c.LinkId==clip.LinkId&&Track(c.TrackId)?.Locked!=true).ToList():[clip];
        if(history)PushHistory();
        var link=targets.Count>1?NewId("link"):null;
        var right=new List<string>();
        foreach(var c in targets){
            double rel=time-c.Start;
            if(rel<=MinPart||rel>=c.Duration-MinPart)continue;
            var r=JsonSerializer.Deserialize<Clip>(JsonSerializer.Serialize(c,Json),Json)!;
            r.Id=NewId("clip");r.Start=time;r.Duration=c.Duration-rel;r.SourceIn=c.SourceIn+rel*(c.Speed==0?1:c.Speed);
            r.LinkId=link;r.FadeIn=0;r.DissolveIn=0;
            c.Duration=rel;c.FadeOut=Math.Min(c.FadeOut,rel);c.DissolveOut=0;
            Project.Clips.Add(r);right.Add(r.Id);
        }
        if(right.Count==0)return false;
        Select(right,false);Emit("project");
        return true;
    }
    public bool SplitAtPlayhead(){
        double t=Playhead;
        bool Inside(Clip c)=>t>c.Start+MinPart&&t<c.End-MinPart;
        var chosen=Selected.Select(Clip).Where(c=>c!=null&&Inside(c)).Cast<Clip>().ToList();
        var candidates=chosen.Count>0?chosen:Project.Clips.Where(Inside).ToList();
        if(candidates.Count==0)return false;
        PushHistory();
        var links=new HashSet<string>();bool any=false;
        foreach(var c in candidates){
            if(c.LinkId!=null&&!links.Add(c.LinkId))continue;
            if(SplitAt(c.Id,t,false))any=true;
        }
        return any;
    }
    public void Unlink(){
        if(Selected.Count==0)return;
        PushHistory();
        foreach(var id in Selected)if(Clip(id) is {} c)c.LinkId=null;
        Emit("project");
    }
    public void DeleteSelected(bool ripple=false){
        var gone=Project.Clips.Where(c=>Selected.Contains(c.Id)&&Track(c.TrackId)?.Locked!=true).ToList();
        if(gone.Count==0)return;
        PushHistory();
        var ids=gone.Select(c=>c.Id).ToHashSet();
        Project.Clips.RemoveAll(c=>ids.Contains(c.Id));
        if(ripple)foreach(var group in gone.GroupBy(c=>c.TrackId))
            foreach(var rem in group.OrderByDescending(c=>c.Start))
                foreach(var c in Project.Clips)if(c.TrackId==group.Key&&c.Start>=rem.Start)c.Start=Math.Max(0,c.Start-rem.Duration);
        Selected.Clear();
        Emit("selection");Emit("project");
    }
    // Changes a clip; a new speed keeps the same source range, so the clip (and its linked partner) gets longer or shorter.
    public void Update(string clipId,Action<Clip> change,bool history=false){
        var clip=Clip(clipId);
        if(clip==null)return;
        if(history)PushHistory();
        double speed=clip.Speed,span=clip.Duration*(clip.Speed==0?1:clip.Speed);
        change(clip);
        if(clip.Speed!=speed){
            clip.Speed=Math.Clamp(clip.Speed,0.25,4);
            clip.Duration=Math.Max(0.1,span/clip.Speed);
            if(clip.LinkId!=null)foreach(var o in Project.Clips)if(o.Id!=clip.Id&&o.LinkId==clip.LinkId){o.Speed=clip.Speed;o.Duration=clip.Duration;}
        }
        Emit("project");
    }
    public void UpdateTrack(string trackId,Action<Track> change){
        if(Track(trackId) is not {} t)return;
        change(t);Emit("tracks");
    }
    public void SetResolution(int width,int height,double fps){
        PushHistory();
        Project.Width=Math.Max(160,(int)Math.Round(width/2d)*2);
        Project.Height=Math.Max(120,(int)Math.Round(height/2d)*2);
        if(double.IsFinite(fps)&&fps>=10)Project.Fps=Math.Round(fps*1000)/1000;
        Emit("project");
    }
    public void Load(Sequence data){
        PushHistory();
        Project=data;
        Selected.Clear();
        SetPlayhead(0);
        Emit("project");Emit("tracks");Emit("selection");
    }
    public void Reset(){
        PushHistory();
        Project=new();
        Selected.Clear();
        SetPlayhead(0);
        Emit("project");Emit("tracks");Emit("selection");
    }
    public string Save()=>JsonSerializer.Serialize(Project,Json);
    public static Sequence? Parse(string json)=>JsonSerializer.Deserialize<Sequence>(json,Json);
}
