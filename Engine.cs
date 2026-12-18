using System.Runtime.InteropServices;
using System.Globalization;
using System.Diagnostics;
using System.Text;
namespace Frameway;

sealed class Engine : IDisposable {
    const string Lib="libmpv-2.dll";
    [DllImport(Lib)] static extern IntPtr mpv_create();
    [DllImport(Lib)] static extern int mpv_initialize(IntPtr h);
    [DllImport(Lib)] static extern void mpv_terminate_destroy(IntPtr h);
    [DllImport(Lib)] static extern void mpv_free(IntPtr v);
    [DllImport(Lib)] static extern int mpv_set_option_string(IntPtr h,string key,[MarshalAs(UnmanagedType.LPUTF8Str)]string val);
    [DllImport(Lib)] static extern int mpv_set_property_string(IntPtr h,string key,[MarshalAs(UnmanagedType.LPUTF8Str)]string val);
    [DllImport(Lib)] static extern IntPtr mpv_get_property_string(IntPtr h,string key);
    [DllImport(Lib)] static extern int mpv_command_async(IntPtr h,ulong id,IntPtr[] args);
    [DllImport(Lib)] static extern IntPtr mpv_wait_event(IntPtr h,double seconds);
    [DllImport(Lib)] static extern IntPtr mpv_error_string(int error);
    [DllImport(Lib)] static extern int mpv_request_log_messages(IntPtr h,string level);
    [StructLayout(LayoutKind.Sequential)] struct Event {public int Id,Error;public ulong Tag;public IntPtr Data;}
    [StructLayout(LayoutKind.Sequential)] struct Log {public IntPtr Prefix,Level,Text;}
    IntPtr h;
    public Action<string>? Error;
    public Action? Loaded;
    public Engine(IntPtr window) {
        h=mpv_create();
        if(h==0) throw new Exception("Unable to create libmpv");
        void Opt(string k,string v) {
            int r=mpv_set_option_string(h,k,v);
            if(r<0) throw new Exception(k+" "+v+" "+Why(r));
        }
        Opt("config","no"); Opt("load-scripts","no"); Opt("ytdl","no");
        Opt("wid",window.ToInt64().ToString()); Opt("vo","gpu-next"); Opt("gpu-api","d3d11");
        Opt("hwdec","d3d11va,auto"); Opt("keep-open","yes"); Opt("idle","yes");
        Opt("volume-max",Media.MaxVolume.ToString()); // allow a software boost past 100%
        Opt("image-display-duration","inf"); Opt("input-default-bindings","no");
        Opt("input-vo-keyboard","no"); Opt("osc","no"); Opt("osd-level","0");
        Opt("image-lut-type","normalized"); Opt("screenshot-format","jpg"); Opt("screenshot-jpeg-quality","92");
        Opt("demuxer-max-bytes","128MiB"); Opt("demuxer-max-back-bytes","32MiB");
        mpv_set_option_string(h,"sub-use-margins","yes");
        int code=mpv_initialize(h);
        if(code<0)throw new Exception(Why(code));
        mpv_request_log_messages(h,"error");
    }
    static string Why(int n)=>Marshal.PtrToStringUTF8(mpv_error_string(n))??"Playback error";
    public string Get(string key){
        var p=mpv_get_property_string(h,key);
        if(p==0)return "";
        try{return Marshal.PtrToStringUTF8(p)??"";}finally{mpv_free(p);}
    }
    public double Num(string k)=>double.TryParse(Get(k),CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)?n:0;
    public void Set(string k,object value){
        int n=mpv_set_property_string(h,k,Convert.ToString(value,CultureInfo.InvariantCulture)!);
        if(n<0)Error?.Invoke(k+" "+Why(n));
    }
    // For cosmetic properties: an unsupported value is ignored instead of reported.
    public void Try(string k,object value)=>mpv_set_property_string(h,k,Convert.ToString(value,CultureInfo.InvariantCulture)!);
    public void Cmd(params string[] words){
        IntPtr[] args=new IntPtr[words.Length+1];
        try{
            for(int i=0;i<words.Length;i++)args[i]=Marshal.StringToCoTaskMemUTF8(words[i]);
            var n=mpv_command_async(h,1,args);
            if(n<0)Error?.Invoke(Why(n));
        }finally{foreach(var p in args)if(p!=0)Marshal.FreeCoTaskMem(p);}
    }
    // Decoder log lines are not shown on their own: formats the GPU can't decode (such as
    // H.264 4:2:2 10-bit) log "no frame!" while mpv falls back to the CPU and then play fine.
    // The last line is kept and only surfaces if the file really fails to play.
    string lastLog="";
    public void Pump(){
        for(int i=0;i<128;i++){
            var e=Marshal.PtrToStructure<Event>(mpv_wait_event(h,0));
            if(e.Id==0)break;
            if(e.Id==8){lastLog="";Loaded?.Invoke();}
            if(e.Id==7&&e.Data!=0){
                int reason=Marshal.ReadInt32(e.Data);
                if(reason==4){
                    var why=Why(Marshal.ReadInt32(e.Data,4));
                    Error?.Invoke("Can't play this file: "+(lastLog!=""?lastLog:why));
                    lastLog="";
                }
            }
            if(e.Id==5&&e.Error<0)Error?.Invoke(Why(e.Error));
            if(e.Id==2){
                var m=Marshal.PtrToStructure<Log>(e.Data);
                var text=(Marshal.PtrToStringUTF8(m.Text)??"").Trim();
                if(text!="")lastLog=text;
            }
        }
    }
    public void Dispose(){if(h!=0)mpv_terminate_destroy(h); h=0;}
}

static class Media {
#if FRAMEWAY_DEV
    public const string Name="Frameway Dev";
#else
    public const string Name="Frameway";
#endif
    public const int MaxVolume=150;
    public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Name);
    public static readonly string Photos=".jpg .jpeg .png .bmp .webp .gif .tiff .tif .avif .jxl .heic .heif";
    const string Movies=".mov .mp4 .mkv .m4v .webm .avi .mts .m2ts .mpg .mpeg .wmv .flv .ts .mxf .vob .3gp .ogv .m2v .h265 .hevc";
    public static bool Photo(string path)=>Photos.Split(' ').Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
    public static bool Valid(string path)=>Photo(path)||Movies.Split(' ').Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
    // Folder browsing skips what File Explorer hides by default, plus macOS "._" companion files,
    // which carry a video extension but no picture.
    public static bool Shown(string path){
        if(Path.GetFileName(path).StartsWith("._"))return false;
        try{return (File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.System))==0;}catch{return false;}
    }
    public static string Id(string path)=>Id(path,path);
    // name: what identifies the file in the key; path: where to read its modified time.
    public static string Id(string name,string path){
        var f=new FileInfo(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name+f.LastWriteTimeUtc.Ticks)));
    }
    public static Process Run(params string[] args){
        var bundled=Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe");
        var info=new ProcessStartInfo(File.Exists(bundled)?bundled:"ffmpeg.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in args)info.ArgumentList.Add(a);
        return Process.Start(info)!;
    }
    public static string Vlog(){
        string file=Path.Combine(Root,"V-Log to Rec.709.cube");
        if(File.Exists(file))return file;
        // Panasonic V-Log inverse and V-Gamut to linear BT.709, then a filmic tone curve.
        // A plain BT.709 OETF clips everything ~2.5 stops over middle gray, which reads as
        // overexposed; the curve (ACES fit) rolls highlights off and lands gray near 44%.
        double Lin(double x)=>x<.181?(x-.125)/5.6:Math.Pow(10,(x-.598206)/.241514)-.00873;
        double Out(double x){
            x=Math.Max(0,x)*.6;
            double y=x*(2.51*x+.03)/(x*(2.43*x+.59)+.14);
            return Math.Pow(Math.Clamp(y,0,1),1/2.4);
        }
        using var w=new StreamWriter(file,false,new UTF8Encoding(false));
        w.WriteLine("LUT_3D_SIZE 33");
        for(int b=0;b<=32;b++)for(int g=0;g<=32;g++)for(int r=0;r<=32;r++){
            double R=Lin(r/32d),G=Lin(g/32d),B=Lin(b/32d);
            w.WriteLine(FormattableString.Invariant($"{Out(1.806576*R-.695697*G-.110879*B):F6} {Out(-.17009*R+1.305955*G-.135865*B):F6} {Out(-.025206*R-.154468*G+1.179674*B):F6}"));
        }
        return file;
    }
}


