using System.Diagnostics;

namespace Frameway.Edit;

// The editor's transport (CutLite's PlaybackEngine): play, pause, frame steps, L shuttle at 1x/2x/4x and
// loop. Each visible video clip under (or just ahead of) the playhead has a FrameStream; while paused,
// one still frame per clip is decoded shortly after the playhead stops moving. Playing forward, the
// sound card's clock is the playhead; with nothing to hear it still runs (silence), so the same clock
// serves every edit. The monitor asks Layers() what to draw.
sealed class Playback : IDisposable {
    readonly Editor editor;
    public readonly AudioEngine Audio;
    public bool Playing{get;private set;}
    public double Shuttle{get;private set;}=1;
    public bool Loop;
    // Clip shown without its grade (Color > Original), monitor only.
    public string? Bypass;
    public string Status{get;private set;}="";
    public bool Waiting{get;private set;}
    public event Action? Redraw;
    public event Action? StateChanged;
    readonly Dictionary<string,FrameStream> streams=[];
    bool advancing;
    long stillDue;
    readonly Stopwatch wall=new();
    double wallOrigin;

    public Playback(Editor editor){
        this.editor=editor;
        Audio=new AudioEngine(editor);
        editor.Changed+=what=>{
            if(what=="playhead"&&!advancing){
                // Moved by hand: while playing, restart sound and pictures from there; paused, decode a still soon.
                if(Playing){Log("restart: playhead moved by "+new StackTrace().GetFrame(3)?.GetMethod()?.Name);Restart();}
                else{stillDue=Environment.TickCount64+40;}
            }
            if(what is "project" or "tracks"){
                Audio.Sync();
                if(!Playing)stillDue=Environment.TickCount64+40;
                Redraw?.Invoke();
            }
        };
    }
    public double Total=>editor.TotalDuration;
    // Playback diagnostics, once a second while playing: %LOCALAPPDATA%\Frameway\editor-playback.log (last 400 lines).
    long nextLog;
    static readonly string LogFile=Path.Combine(Media.Root,"editor-playback.log");
    public static void Log(string line){
        try{
            var lines=File.Exists(LogFile)?File.ReadAllLines(LogFile).TakeLast(399).ToList():[];
            lines.Add($"{DateTime.Now:HH:mm:ss.fff} {line}");
            File.WriteAllLines(LogFile,lines);
        }catch{}
    }

    public void Play(double rate=1){
        if(Total<=0)return;
        Log($"play from {editor.Playhead:0.00} at {rate}x");
        if(editor.Playhead>=Total-0.01&&rate>0)editor.SetPlayhead(0);
        Playing=true;Shuttle=rate;Waiting=true;
        Audio.Stop();
        StopFrames();
        StateChanged?.Invoke();
    }
    void Restart(){
        Audio.Stop();StopFrames();Waiting=true;
    }
    public void Pause(){
        if(!Playing)return;
        Playing=false;Shuttle=1;Waiting=false;
        Audio.Stop();
        StopFrames();
        stillDue=Environment.TickCount64;
        StateChanged?.Invoke();
    }
    public void Toggle(){if(Playing)Pause();else Play(1);}
    public void Step(int dir){
        Pause();
        editor.SetPlayhead(Math.Max(0,editor.Playhead+dir/(editor.Project.Fps>0?editor.Project.Fps:30)));
    }
    // L speeds up (1x, 2x, 4x), K stops. Reverse (J) comes in a later phase.
    public void ShuttleForward(){
        if(!Playing||Shuttle<=0){Play(1);return;}
        double next=Shuttle<2?2:4;
        if(next!=Shuttle){Play(next);}
    }
    // Old streams stay "held" until their replacement shows a frame, so changing a setting, seeking or
    // starting playback swaps the picture in place instead of flashing black while FFmpeg starts.
    readonly Dictionary<string,FrameStream> held=[];
    void Hold(string id,FrameStream old){
        // A stream that never showed a frame (several changes in a row, like dragging a slider) can't
        // replace the picture on screen: drop it and keep holding the last real frame.
        if(old.Frame==null){old.Dispose();return;}
        if(held.Remove(id,out var older)&&older!=old)older.Dispose();
        held[id]=old;
    }
    void StopFrames(){
        foreach(var (id,s) in streams)Hold(id,s);
        streams.Clear();
    }
    void DropHeld(){foreach(var h in held.Values)h.Dispose();held.Clear();}

    // Called every display frame by the editor page.
    public void Tick(){
        if(Playing){
            if(Waiting){
                if(!Sync(editor.Playhead))return;
                Waiting=false;
                // Everything is ready: start the clock from here.
                Audio.Play(editor.Playhead,Shuttle);
                wall.Restart();wallOrigin=editor.Playhead;
                Redraw?.Invoke();
                return;
            }
            double t=Audio.Running?Audio.Clock:wallOrigin+wall.Elapsed.TotalSeconds*Shuttle;
            if(t>=Total){
                if(Loop&&Total>0){advancing=true;editor.SetPlayhead(0);advancing=false;Restart();return;}
                advancing=true;editor.SetPlayhead(Total);advancing=false;
                Pause();return;
            }
            advancing=true;editor.SetPlayhead(t);advancing=false;
            Sync(t);
            if(Environment.TickCount64>=nextLog){
                nextLog=Environment.TickCount64+1000;
                Log($"t={t:0.00} starved={AudioEngine.Starved} starts={AudioEngine.Starts} maxGapMs={AudioEngine.MaxGap:0} slowestMixMs={AudioEngine.MaxMix:0.0} streams={streams.Count} waiting={Waiting}");
                AudioEngine.MaxGap=0;AudioEngine.MaxMix=0;
            }
            Redraw?.Invoke();
            return;
        }
        if(stillDue>0&&Environment.TickCount64>=stillDue){
            stillDue=0;StopFrames();Waiting=true;
        }
        if(Waiting&&Sync(editor.Playhead)){Waiting=false;Redraw?.Invoke();}
    }
    // Makes sure every visible video clip at t (and about to start) has a stream; false until they have pictures.
    bool Sync(double t){
        double rate=Playing?Shuttle:0;
        var used=new HashSet<string>();
        var active=new List<FrameStream>();
        foreach(var clip in editor.Project.Clips){
            if(clip.Type is not ("video" or "image")||editor.Track(clip.TrackId)?.Visible==false)continue;
            bool inRange=t>=clip.Start&&t<clip.End;
            bool upcoming=rate>0&&clip.Start>t&&clip.Start-t<0.35*rate;
            if(!inRange&&!upcoming)continue;
            if(editor.Media(clip.MediaId) is not {} media)continue;
            used.Add(clip.Id);
            var picture=Bypass==clip.Id?Ungraded(clip):clip;
            double r=clip.Type=="image"?0:rate;
            streams.TryGetValue(clip.Id,out var stream);
            // A still is made for one moment, so a moved playhead needs a new one too.
            if(stream==null||stream.Key!=FrameStream.KeyOf(picture,r)||r!=0&&t<stream.Start&&!upcoming||r==0&&clip.Type!="image"&&Math.Abs(stream.Start-t)>1e-6||stream.Error!=null&&!Playing){
                if(stream!=null)Hold(clip.Id,stream);
                stream=new FrameStream(picture,media,upcoming?clip.Start:clip.Type=="image"?clip.Start:t,r);
                streams[clip.Id]=stream;
            }
            if(inRange)active.Add(stream);
        }
        foreach(var (id,s) in streams.ToList())if(!used.Contains(id)){s.Dispose();streams.Remove(id);}
        foreach(var id in held.Keys.Where(id=>!used.Contains(id)).ToList()){held[id].Dispose();held.Remove(id);}
        var failed=active.FirstOrDefault(s=>s.Error!=null||!s.Ended&&!s.Ready&&Environment.TickCount64-s.LastData>8000);
        if(failed!=null){
            Status=failed.Error??"The picture stopped coming. Press Play to try again.";
            if(Playing){Playing=false;Audio.Stop();StateChanged?.Invoke();}
            Waiting=false;Redraw?.Invoke();
            return false;
        }
        Status="";
        if(active.Any(s=>!s.Ready))return false;
        foreach(var s in active)s.At(t);
        // The new pictures are in: let go of the held ones.
        foreach(var (id,s) in streams)if(s.Frame!=null&&held.Remove(id,out var old))old.Dispose();
        return true;
    }
    static Clip Ungraded(Clip c){
        var copy=System.Text.Json.JsonSerializer.Deserialize<Clip>(System.Text.Json.JsonSerializer.Serialize(c,Editor.Json),Editor.Json)!;
        copy.Conversion=null;copy.Grade=null;copy.Lut=null;
        return copy;
    }
    // The preview size changed: decode the paused frame again at the new size.
    public void Refresh(){if(!Playing)stillDue=Environment.TickCount64+60;}
    public FrameStream? StreamOf(string clipId)=>streams.GetValueOrDefault(clipId);
    // CutLite's computeClipAlpha: opacity times the fade (or dissolve) ramps.
    public static double Alpha(Clip c,double t){
        double a=Math.Clamp(c.Opacity,0,1),rel=t-c.Start;
        double fi=Math.Max(c.FadeIn,c.DissolveIn),fo=Math.Max(c.FadeOut,c.DissolveOut);
        if(fi>0.005&&rel<fi)a*=Math.Clamp(rel/fi,0,1);
        if(fo>0.005&&rel>c.Duration-fo)a*=Math.Clamp((c.Duration-rel)/fo,0,1);
        return a;
    }
    // What the monitor shows at t: V1 first (bottom), then V2; each clip with its stream if it has one.
    public IEnumerable<(Clip clip,FrameStream? stream)> Layers(double t){
        var tracks=editor.Project.Tracks.Where(tr=>tr.Video&&tr.Visible).Reverse();
        foreach(var tr in tracks)
            foreach(var c in editor.Project.Clips.Where(c=>c.TrackId==tr.Id&&c.Visual&&t>=c.Start&&t<c.End).OrderBy(c=>c.Start))
                yield return (c,streams.GetValueOrDefault(c.Id) is {Frame:not null} live?live:held.GetValueOrDefault(c.Id)??streams.GetValueOrDefault(c.Id));
    }
    public void Dispose(){Audio.Dispose();StopFrames();DropHeld();}
}
