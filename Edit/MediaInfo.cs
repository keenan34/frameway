using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Frameway.Edit;

// What a file holds (CutLite's probeMedia) and its waveform (extractWaveform). Frameway ships no
// ffprobe, so probing opens the file in a hidden libmpv instance (no video or audio output) and
// reads the demuxer's stream info; that is the same libmpv the player uses.
static class MediaInfo {
    public static readonly string[] AudioTypes=[".wav",".mp3",".m4a",".aac",".flac",".ogg",".opus",".wma",".aif",".aiff"];
    public static bool Audio(string path)=>AudioTypes.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
    public static bool Usable(string path)=>Media.Valid(path)||Audio(path);

    const string Lib="libmpv-2.dll";
    [DllImport(Lib)] static extern IntPtr mpv_create();
    [DllImport(Lib)] static extern int mpv_initialize(IntPtr h);
    [DllImport(Lib)] static extern int mpv_set_option_string(IntPtr h,string key,[MarshalAs(UnmanagedType.LPUTF8Str)]string val);
    [DllImport(Lib)] static extern IntPtr mpv_get_property_string(IntPtr h,string key);
    [DllImport(Lib)] static extern int mpv_command(IntPtr h,IntPtr[] args);
    [DllImport(Lib)] static extern IntPtr mpv_wait_event(IntPtr h,double seconds);
    [DllImport(Lib)] static extern void mpv_free(IntPtr v);
    [StructLayout(LayoutKind.Sequential)] struct Event {public int Id,Error;public ulong Tag;public IntPtr Data;}
    static IntPtr probe;
    static readonly object gate=new();

    static string Get(string key){
        var p=mpv_get_property_string(probe,key);
        if(p==0)return "";
        try{return Marshal.PtrToStringUTF8(p)??"";}finally{mpv_free(p);}
    }
    static double Num(string key)=>double.TryParse(Get(key),CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)?n:0;
    static void Command(params string[] words){
        var args=new IntPtr[words.Length+1];
        try{
            for(int i=0;i<words.Length;i++)args[i]=Marshal.StringToCoTaskMemUTF8(words[i]);
            mpv_command(probe,args);
        }finally{foreach(var p in args)if(p!=0)Marshal.FreeCoTaskMem(p);}
    }
    // Blocking: call it off the UI thread. Returns null for files that can't be opened.
    public static MediaItem? Probe(string path){
        lock(gate){
            if(probe==0){
                probe=mpv_create();
                foreach(var (k,v) in new[]{("config","no"),("load-scripts","no"),("ytdl","no"),("vo","null"),("ao","null"),("pause","yes"),
                    ("idle","yes"),("osc","no"),("audio-display","no"),("image-display-duration","inf"),("demuxer-max-bytes","4MiB"),("cache","no")})
                    mpv_set_option_string(probe,k,v);
                if(mpv_initialize(probe)<0){probe=0;return null;}
            }
            Command("loadfile",path,"replace");
            var until=Environment.TickCount64+15000;
            bool loaded=false;
            while(Environment.TickCount64<until){
                var e=Marshal.PtrToStructure<Event>(mpv_wait_event(probe,0.5));
                if(e.Id==8){loaded=true;break;}         // file loaded
                if(e.Id==7&&e.Data!=0&&Marshal.ReadInt32(e.Data)==4)break; // ended with an error
            }
            try{
                if(!loaded)return null;
                bool photo=Media.Photo(path),cover=Get("current-tracks/video/albumart")=="yes";
                bool video=Get("current-tracks/video/codec")!=""&&!cover;
                bool audio=Get("current-tracks/audio/codec")!="";
                if(!video&&!audio)return null;
                double duration=Num("duration");
                if(photo||duration<=0)duration=photo?5:duration;
                double fps=Num("current-tracks/video/demux-fps");
                return new MediaItem{
                    Id=Media.Id(path)[..16].ToLowerInvariant(),Path=path,Name=Path.GetFileName(path),
                    Kind=photo?"image":video?"video":"audio",HasVideo=video,HasAudio=audio&&!photo,
                    Duration=Math.Max(0.1,Math.Round(duration,3)),
                    Width=(int)Num("current-tracks/video/demux-w"),Height=(int)Num("current-tracks/video/demux-h"),
                    Fps=video&&fps>0?fps:30,VideoCodec=Get("current-tracks/video/codec"),Rotation=(int)Num("current-tracks/video/demux-rotation"),
                };
            }finally{Command("stop");}
        }
    }

    // Peak per 1/40 s of the sound mixed to mono at 8 kHz, cached by file version (CutLite's extractWaveform).
    public const int PeaksPerSec=40;
    static readonly string Waves=Path.Combine(Media.Root,"Waveforms");
    public static async Task<float[]?> Peaks(MediaItem media,CancellationToken token=default){
        var cached=Path.Combine(Waves,Media.Id(media.Path)+".json");
        try{if(File.Exists(cached))return JsonSerializer.Deserialize<float[]>(await File.ReadAllTextAsync(cached,token));}catch{}
        const int rate=8000,per=rate/PeaksPerSec;
        var bundled=Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe");
        var info=new ProcessStartInfo(File.Exists(bundled)?bundled:"ffmpeg.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"-hide_banner","-loglevel","error","-i",media.Path,"-vn","-ac","1","-ar",rate.ToString(),"-f","s16le","pipe:1"})info.ArgumentList.Add(a);
        using var p=Process.Start(info)!;
        using var stop=token.Register(()=>{try{p.Kill();}catch{}});
        _=p.StandardError.ReadToEndAsync();
        var peaks=new List<float>();
        var buf=new byte[1<<16];int count=0,odd=-1;float max=0;
        var stream=p.StandardOutput.BaseStream;
        int n;
        while((n=await stream.ReadAsync(buf,token))>0){
            int i=0;
            if(odd>=0){Add((short)(odd|buf[0]<<8));i=1;odd=-1;}
            for(;i+1<n;i+=2)Add((short)(buf[i]|buf[i+1]<<8));
            if(i<n)odd=buf[i];
        }
        void Add(short s){
            float v=Math.Abs(s/32768f);
            if(v>max)max=v;
            if(++count>=per){peaks.Add(MathF.Round(max*1000)/1000);max=0;count=0;}
        }
        await p.WaitForExitAsync(token);
        if(count>0)peaks.Add(MathF.Round(max*1000)/1000);
        if(peaks.Count==0)return null;
        var result=peaks.ToArray();
        try{Directory.CreateDirectory(Waves);await File.WriteAllTextAsync(cached,JsonSerializer.Serialize(result),token);}catch{}
        return result;
    }
}
