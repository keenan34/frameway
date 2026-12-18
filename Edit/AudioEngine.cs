using System.Diagnostics;
using System.Globalization;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Frameway.Edit;

// The editor's sound (CutLite's Web Audio graph in public/js/playback.js): every audio clip near the
// playhead gets an FFmpeg decoder (48 kHz float stereo, its speed applied with atempo as the export
// does); a mixer sums them with the clip's gain and fades, the track's volume, pan, mute and solo, and
// the master volume, and hands the result to the sound card. The sound card's played position is the
// playback clock, so picture and sound can't drift apart. Peak meters come from the mixed samples.
sealed class AudioEngine : IDisposable, ISampleProvider {
    const int Rate=48000;
    public WaveFormat WaveFormat{get;}=WaveFormat.CreateIeeeFloatWaveFormat(Rate,2);
    readonly Editor editor;
    // WASAPI shared mode, the same Windows audio path the player (mpv) uses. The old waveOut path with
    // floating-point samples came out mangled on some sound drivers even though the mix itself was clean.
    WasapiOut? output;
    double origin;          // timeline time where the current run started
    double rate=1;          // shuttle rate (L: 1, 2, 4)
    long rendered;          // sample frames handed to the sound card since the run started
    readonly object gate=new();
    readonly Dictionary<string,Source> sources=[];
    Sequence? project;      // the project as of the last Sync (the mixer reads it on its own thread)
    Dictionary<string,(bool active,double volumeDb,double pan)> tracks=[];
    // Peak levels since the last read: per audio track and the master, left and right.
    readonly Dictionary<string,(float l,float r)> peaks=[];
    (float l,float r) masterPeak;
    float limit=1f;
    public bool Running=>output!=null;

    public AudioEngine(Editor editor){this.editor=editor;}

    // A decoder for one clip, from a timeline time on; samples wait in a ring for the mixer.
    sealed class Source:IDisposable {
        public readonly Clip Clip;public readonly double From;
        readonly float[] ring=new float[Rate*2*3]; // 3 s of stereo
        int head,tail,count;
        public bool Done;
        readonly Process? process;
        readonly CancellationTokenSource stop=new();
        public Source(Clip clip,MediaItem media,double from,double rate){
            Clip=clip;From=from;
            double speed=clip.Speed==0?1:clip.Speed;
            double sourceTime=clip.SourceIn+(from-clip.Start)*speed;
            var bundled=Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe");
            var info=new ProcessStartInfo(File.Exists(bundled)?bundled:"ffmpeg.exe"){UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true};
            var filters=Exporter.AtempoChain(speed);
            // Shuttle speeds stack on the clip's speed; atempo keeps the pitch, like the browser did.
            for(double s=rate;s>1.001;s/=2)filters.AddRange(Exporter.AtempoChain(Math.Min(2,s)));
            var args=new List<string>{"-nostdin","-v","error","-ss",Math.Max(0,sourceTime).ToString("0.000000",CultureInfo.InvariantCulture),
                "-i",media.Path,"-map","0:a:0","-vn","-t",((clip.End-from)*speed+0.1).ToString("0.000",CultureInfo.InvariantCulture)};
            if(filters.Count>0)args.AddRange(["-af",string.Join(',',filters)]);
            args.AddRange(["-ac","2","-ar",Rate.ToString(),"-f","f32le","pipe:1"]);
            foreach(var a in args)info.ArgumentList.Add(a);
            try{process=Process.Start(info);}catch{Done=true;return;}
            try{process!.PriorityClass=ProcessPriorityClass.AboveNormal;}catch{}
            _=process!.StandardError.ReadToEndAsync();
            new Thread(Pump){IsBackground=true,Priority=ThreadPriority.AboveNormal,Name="Frameway audio decoder"}.Start();
        }
        void Pump(){
            var bytes=new byte[16384];var stream=process!.StandardOutput.BaseStream;int keep=0;
            try{
                while(!stop.IsCancellationRequested){
                    int n=stream.Read(bytes,keep,bytes.Length-keep);
                    if(n<=0)break;
                    n+=keep;int floats=n/4;
                    for(int i=0;i<floats;i++){
                        float v=BitConverter.ToSingle(bytes,i*4);
                        while(true){
                            lock(ring){if(count<ring.Length){ring[tail]=v;tail=(tail+1)%ring.Length;count++;break;}}
                            if(stop.IsCancellationRequested)return;
                            Thread.Sleep(5);
                        }
                    }
                    keep=n-floats*4;
                    if(keep>0)Buffer.BlockCopy(bytes,floats*4,bytes,0,keep);
                }
            }catch{}
            finally{Done=true;}
        }
        public int Buffered{get{lock(ring)return count/2;}}
        // Stereo frames taken or skipped so far: the mixer compares it with where the clip should be.
        public long Taken;
        // Takes one stereo frame; false while the decoder hasn't caught up (silence is played instead).
        public bool Take(out float l,out float r){
            lock(ring){
                if(count<2){l=r=0;return false;}
                l=ring[head];r=ring[(head+1)%ring.Length];head=(head+2)%ring.Length;count-=2;
                Taken++;
                return true;
            }
        }
        // Drops frames after a stall so the clip stays in sync instead of sliding late.
        public void Skip(long frames){
            lock(ring){
                long n=Math.Min(frames,count/2);
                head=(int)((head+n*2)%ring.Length);count-=(int)(n*2);Taken+=n;
            }
        }
        public void Dispose(){stop.Cancel();try{if(process is {HasExited:false})process.Kill();}catch{}process?.Dispose();}
    }

    // Starts sound at a timeline time. Reverse play is silent, as in CutLite.
    // Diagnostics: sample frames a decoder couldn't supply, and how many times sound (re)started.
    public static long Starved,Starts;
    public void Play(double from,double shuttle){
        Starts++;
        Stop();
        lock(gate){
            origin=from;rate=shuttle;rendered=0;
            Sync();
        }
        if(shuttle<=0)return;
        // Open the decoders for what's under the playhead first and give them up to a second to fill
        // 0.25 s each, so playback doesn't start with a gap (a click).
        lock(gate){
            foreach(var c in project?.Clips??[]){
                if(c.Type!="audio"||c.End<=from||c.Start>from+0.5||sources.ContainsKey(c.Id))continue;
                if(editor.Media(c.MediaId) is {HasAudio:true} m)sources[c.Id]=new Source(c,m,Math.Max(from,c.Start),shuttle);
            }
        }
        var until=Environment.TickCount64+1000; // a 4K camera file takes FFmpeg about half a second to open
        while(Environment.TickCount64<until){
            bool ready;lock(gate)ready=sources.Values.All(x=>x.Done||x.Buffered>=Rate/4||x.From>from);
            if(ready)break;
            Thread.Sleep(10);
        }
        output=new WasapiOut(AudioClientShareMode.Shared,true,150);
        output.Init(this);
        output.Play();
        // NAudio's playback thread mixes every buffer; keep it ahead of the video decoders.
        playThreadBoost=true;
    }
    public void Stop(){
        var o=output;output=null;
        if(o!=null){try{o.Stop();}catch{}o.Dispose();}
        lock(gate){foreach(var s in sources.Values)s.Dispose();sources.Clear();}
    }
    // The time the listener is hearing now: start plus what the sound card has actually played.
    public double Clock{get{
        var o=output;
        if(o==null)return origin;
        long bytes;try{bytes=o.GetPosition();}catch{bytes=0;}
        return origin+bytes/(double)o.OutputWaveFormat.AverageBytesPerSecond*rate;
    }}
    // Picks up edits (gains, mutes, moved clips) without restarting; clips that changed are re-decoded.
    public void Sync(){
        lock(gate){
            project=editor.Project;
            tracks=Exporter.AudioTracks(project.Tracks);
            var known=project.Clips.Where(c=>c.Type=="audio").ToDictionary(c=>c.Id);
            foreach(var (id,s) in sources.ToList())
                if(!known.TryGetValue(id,out var c)||c.Start!=s.Clip.Start||c.SourceIn!=s.Clip.SourceIn||c.Speed!=s.Clip.Speed||c.Duration!=s.Clip.Duration||c.MediaId!=s.Clip.MediaId){
                    s.Dispose();sources.Remove(id);
                }
        }
    }
    // Mixer thread: fill the sound card's buffer.
    bool playThreadBoost;
    public static double MaxGap,MaxMix;static long lastRead;
    // Test hook: sees every mixed buffer handed to the sound card.
    public static Action<float[],int,int>? Tap;
    public int Read(float[] buffer,int offset,int count){
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        if(lastRead!=0)MaxGap=Math.Max(MaxGap,(now-lastRead)*1000.0/System.Diagnostics.Stopwatch.Frequency);
        lastRead=now;
        try{int n=Mix(buffer,offset,count);Tap?.Invoke(buffer,offset,n);return n;}
        finally{MaxMix=Math.Max(MaxMix,(System.Diagnostics.Stopwatch.GetTimestamp()-now)*1000.0/System.Diagnostics.Stopwatch.Frequency);}
    }
    int Mix(float[] buffer,int offset,int count){
        if(playThreadBoost){playThreadBoost=false;try{Thread.CurrentThread.Priority=ThreadPriority.Highest;}catch{}}
        lock(gate){
            var p=project;
            int frames=count/2;
            double t0=origin+rendered/(double)Rate*rate;
            // Open decoders for clips that start within the next 2 s (more at higher shuttle speeds).
            if(p!=null)foreach(var c in p.Clips){
                if(c.Type!="audio"||sources.ContainsKey(c.Id))continue;
                double end=t0+frames/(double)Rate*rate+2*rate;
                if(c.End<=t0||c.Start>end)continue;
                if(editor.Media(c.MediaId) is not {HasAudio:true} m)continue;
                sources[c.Id]=new Source(c,m,Math.Max(t0,c.Start),rate);
            }
            foreach(var (id,s) in sources.ToList())if(s.Clip.End<t0){s.Dispose();sources.Remove(id);}
            // NAudio hands us a byte[] disguised as float[] (WaveBuffer), so Array.Clear would wipe only
            // count bytes, a quarter of the buffer, leaving the last chunk's sound to be mixed in again:
            // a click at every chunk boundary. Clear element by element.
            for(int i=0;i<count;i++)buffer[offset+i]=0;
            double master=p==null||p.MasterMuted?0:Editor.DbToGain(p.MasterVolumeDb);
            float ml=0,mr=0;
            var trackPeak=new Dictionary<string,(float l,float r)>();
            foreach(var s in sources.Values){
                var c=s.Clip;
                if(!tracks.TryGetValue(c.TrackId,out var tr))continue;
                double trackGain=tr.active&&!c.Muted?Editor.DbToGain(tr.volumeDb):0;
                // The export's pan law (linear, never louder than unity on the near side).
                double pl=Math.Min(1,1-tr.pan),pr=Math.Min(1,1+tr.pan);
                float tl=0,trr=0;
                for(int i=0;i<frames;i++){
                    double t=t0+i/(double)Rate*rate;
                    if(t<c.Start||t>=c.End)continue;
                    if(t<s.From)continue;
                    // Each output frame is rate/48000 s of timeline; more than 50 ms behind means a stall.
                    long due=(long)((t-s.From)*Rate/rate);
                    if(due-s.Taken>Rate/20)s.Skip(due-s.Taken);
                    if(!s.Take(out var l,out var r)){Starved++;continue;}
                    double rel=t-c.Start,g=Editor.DbToGain(c.GainDb)*trackGain;
                    if(c.FadeIn>0)g*=Math.Clamp(rel/c.FadeIn,0,1);
                    if(c.FadeOut>0)g*=Math.Clamp((c.Duration-rel)/c.FadeOut,0,1);
                    float L=(float)(l*g*pl),R=(float)(r*g*pr);
                    tl=Math.Max(tl,Math.Abs(L));trr=Math.Max(trr,Math.Abs(R));
                    buffer[offset+i*2]+=(float)(L*master);buffer[offset+i*2+1]+=(float)(R*master);
                }
                var prev=trackPeak.GetValueOrDefault(c.TrackId);
                trackPeak[c.TrackId]=(Math.Max(prev.l,tl),Math.Max(prev.r,trr));
            }
            // The export ends with alimiter at 0.98. The preview uses a gentle limiter: a gain that drops
            // instantly on a peak and recovers over about 100 ms, so loud mixes compress instead of
            // being chopped flat (which is what clipping sounds like).
            for(int i=0;i<count;i+=2){
                float peak=Math.Max(Math.Abs(buffer[offset+i]),Math.Abs(buffer[offset+i+1]));
                float need=peak*limit>0.98f?0.98f/peak:limit;
                limit=need<limit?need:Math.Min(1f,limit+(1f-limit)*0.0002f);
                buffer[offset+i]*=limit;buffer[offset+i+1]*=limit;
            }
            for(int i=0;i<count;i++){
                float v=buffer[offset+i];
                if((i&1)==0)ml=Math.Max(ml,Math.Abs(v));else mr=Math.Max(mr,Math.Abs(v));
            }
            foreach(var (id,pk) in trackPeak){var o=peaks.GetValueOrDefault(id);peaks[id]=(Math.Max(o.l,pk.l),Math.Max(o.r,pk.r));}
            masterPeak=(Math.Max(masterPeak.l,ml),Math.Max(masterPeak.r,mr));
            rendered+=frames;
            return count;
        }
    }
    // Peak since the last call (meters fall back between reads).
    public (float l,float r) TakePeak(string? trackId){
        lock(gate){
            if(trackId==null){var m=masterPeak;masterPeak=default;return m;}
            var p=peaks.GetValueOrDefault(trackId);peaks.Remove(trackId);return p;
        }
    }
    public void Dispose()=>Stop();
}
