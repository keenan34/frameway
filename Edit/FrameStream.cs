using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace Frameway.Edit;

// One clip's picture for the monitor (CutLite's lib/frames.js + public/js/frames.js). FFmpeg decodes a
// window of the clip with whatever GPU decoder Windows has (CutLite was NVIDIA only), drops to the
// timeline's frame rate, scales to at most 1280 px, applies the clip's baked grade LUT and pipes raw
// BGRA frames. At most ten frames wait ahead; their buffers are reused, so playback makes no garbage.
// rate 0 decodes a single still (paused, scrubbing, photos).
sealed class FrameStream : IDisposable {
    const int MaxAhead=10;
    // Decode size: the monitor's real size on screen in device pixels (set by the monitor), so the preview
    // is sharp on big and high-DPI screens without decoding full 4K frames. CutLite always used 1280.
    public static int MaxSide=1280;
    public readonly string Key;
    public readonly double Start,Speed,Rate,Fps;
    public int Width{get;private set;}
    public int Height{get;private set;}
    public int Index{get;private set;}=-1;
    public byte[]? Frame{get;private set;}
    public string? Error{get;private set;}
    public bool Ended{get;private set;}
    public long LastData{get;private set;}=Environment.TickCount64;
    public int Skipped{get;private set;}
    readonly double offset;
    readonly ConcurrentQueue<byte[]> queue=new();
    readonly ConcurrentBag<byte[]> free=[];
    readonly SemaphoreSlim room=new(MaxAhead,MaxAhead);
    readonly CancellationTokenSource stop=new();
    Process? process;

    public static string KeyOf(Clip clip,double rate)=>string.Join('/',MaxSide,clip.MediaId,clip.Start,clip.SourceIn,clip.Duration,clip.Speed,
        clip.Conversion,clip.Lut,clip.Rotation,System.Text.Json.JsonSerializer.Serialize(clip.Grade,Editor.Json),rate);

    public FrameStream(Clip clip,MediaItem media,double time,double rate){
        Key=KeyOf(clip,rate);
        Start=time;Rate=rate;
        Speed=clip.Speed==0?1:clip.Speed;
        bool still=rate==0||clip.Type=="image";
        double mfps=media.Fps>0?media.Fps:30;
        Fps=Math.Min(mfps,60/(Math.Abs(rate==0?1:rate)*Speed));
        double sourceTime=clip.SourceIn+(time-clip.Start)*Speed;
        // Seeks land on the frame at or before the time, especially for pauses and slow motion.
        double aligned=clip.Type=="image"?0:Math.Floor(sourceTime*mfps+0.0001)/mfps;
        offset=(sourceTime-aligned)*Fps;
        double span=Math.Max(1/mfps,clip.SourceIn+clip.Duration*Speed-aligned);
        if(media.Duration>0)span=Math.Min(span,Math.Max(1/mfps,media.Duration-aligned));
        // Size after the file's rotation (FFmpeg turns the picture upright before our filters).
        bool turned=(Math.Abs(media.Rotation)+clip.Rotation)%180==90;
        double w=turned?media.Height:media.Width,h=turned?media.Width:media.Height;
        if(w<=0||h<=0){w=1920;h=1080;}
        // Playing tops out at 1920 px to keep up; a paused frame or photo is decoded at the full on-screen size.
        double scale=Math.Min(1,(still?MaxSide:Math.Min(MaxSide,1920))/Math.Max(w,h));
        Width=Math.Max(2,(int)Math.Round(w*scale/2)*2);Height=Math.Max(2,(int)Math.Round(h*scale/2)*2);
        var filters=new List<string>();
        int limit=1;
        if(!still){
            filters.Add("trim=duration="+span.ToString("0.0000000",CultureInfo.InvariantCulture));
            filters.Add("fps=fps="+Fps.ToString(CultureInfo.InvariantCulture)+":start_time=0:round=up");
            limit=Math.Max(1,(int)Math.Ceiling(span*Fps-1e-6));
        }
        // The clip's own rotation first; the size above already accounts for it.
        if(Exporter.Turn(clip.Rotation) is {} turn)filters.Add(turn);
        // Stills (paused, scrubbing, photos) get the sharper Lanczos scaler; playback keeps a fast one.
        filters.Add($"scale={Width}:{Height}:flags={(still?"lanczos":"bilinear")}");
        filters.AddRange(Grade.Filters(clip));
        filters.Add("format=bgra");
        var args=new List<string>{"-nostdin","-v","error","-hwaccel","auto"};
        if(clip.Type!="image")args.AddRange(["-ss",aligned.ToString("0.0000000",CultureInfo.InvariantCulture)]);
        args.AddRange(["-i",media.Path,"-map","0:v:0","-an","-vf",string.Join(',',filters),"-fps_mode","passthrough",
            "-frames:v",limit.ToString(),"-f","rawvideo","pipe:1"]);
        _=Task.Run(()=>Read(args));
    }
    void Read(List<string> args){
        var token=stop.Token;
        try{
            var bundled=Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe");
            var info=new ProcessStartInfo(File.Exists(bundled)?bundled:"ffmpeg.exe"){UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Media.Root};
            foreach(var a in args)info.ArgumentList.Add(a);
            Directory.CreateDirectory(Media.Root);
            process=Process.Start(info)!;
            // Pictures give way to sound: a late video frame is skipped unseen, a late audio buffer is a click.
            try{process.PriorityClass=ProcessPriorityClass.BelowNormal;}catch{}
            var errors=process.StandardError.ReadToEndAsync(token);
            var output=process.StandardOutput.BaseStream;
            int size=Width*Height*4,count=0;
            while(!token.IsCancellationRequested){
                room.Wait(token);
                var pixels=free.TryTake(out var b)?b:new byte[size];
                int filled=0;
                while(filled<size){
                    int n=output.Read(pixels,filled,size-filled);
                    if(n<=0)break;
                    filled+=n;
                }
                if(filled<size){
                    room.Release();
                    if(!token.IsCancellationRequested&&count==0){
                        process.WaitForExit();
                        var why=errors.IsCompletedSuccessfully?errors.Result.Trim():"";
                        Error=why!=""?why.Split('\n')[^1]:"This clip could not be decoded";
                    }
                    break;
                }
                queue.Enqueue(pixels);count++;
                LastData=Environment.TickCount64;
            }
        }catch(OperationCanceledException){}
        catch(Exception ex){if(!token.IsCancellationRequested)Error=ex.Message;}
        finally{Ended=true;}
    }
    public bool Ready=>Frame!=null||queue.Count>=(Rate!=0?5:1)||Ended&&!queue.IsEmpty;
    // Moves to the frame for this timeline time; frames that are already late are skipped.
    public byte[]? At(double time){
        double elapsed=Math.Abs(time-Start)*Speed;
        // Half-frame tolerance keeps small timing jitter from alternating repeats and double jumps.
        int target=Math.Max(0,(int)Math.Floor(elapsed*Fps+offset+0.5));
        int previous=Index;
        while(Index<target&&queue.TryDequeue(out var next)){
            if(Frame!=null)free.Add(Frame);
            Frame=next;Index++;
            room.Release();
        }
        Skipped+=Math.Max(0,Index-previous-1);
        return Frame;
    }
    public void Dispose(){
        stop.Cancel();
        try{if(process is {HasExited:false})process.Kill();}catch{}
        process?.Dispose();
        queue.Clear();
    }
}
