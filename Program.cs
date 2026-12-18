using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace Frameway;
static class Program {
    [STAThread] static void Main(string[] args){
        CultureInfo.DefaultThreadCurrentCulture=CultureInfo.InvariantCulture;
        ApplicationConfiguration.Initialize();
        Directory.CreateDirectory(Media.Root);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        try{UI.Fluent.Start();Application.Run(new Viewer(args));}
        catch(Exception e){
            File.WriteAllText(Path.Combine(Media.Root,"error.txt"),e.ToString());
            if(!args.Contains("--test"))MessageBox.Show(e.Message,Media.Name);
            Environment.ExitCode=1;
        }
    }
}
class Settings {
    public List<string> Stars{get;set;}=[];
    public List<string> Recent{get;set;}=[];
    public int Volume{get;set;}=70;
    public bool PinStrip{get;set;}
    public bool Advance{get;set;}=true;
    public bool Hide{get;set;}=true;
    public bool Glass{get;set;}=true;
    public bool Captions{get;set;}=true;
    public string CaptionFont{get;set;}="Arial";
    public int CaptionPoints{get;set;}=44;
    public bool CaptionOutline{get;set;}=true;
    public bool CaptionShadow{get;set;}=true;
    public bool CaptionBox{get;set;}
    public string CaptionColor{get;set;}="#FFFFFF";
    public bool CaptionBold{get;set;}
    public bool CaptionItalic{get;set;}
    public string Lut{get;set;}="";
    // Every .cube LUT you have loaded, newest first, and whether the LUT was on when you closed Frameway.
    public List<string> Luts{get;set;}=[];
    public bool LutOn{get;set;}
    public int LutStrength{get;set;}=100;
    // V-Log to Rec.709 conversion layer; null in settings from before the layers were split.
    public bool? Convert{get;set;}
    public double TileWidth{get;set;}=208;
}
partial class Viewer:Form {
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int a,ref int v,int size);
    [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)] static extern int StrCmpLogicalW(string x,string y);
    readonly Panel screen=new(){BackColor=Color.Black,Enabled=false,Visible=false};
    readonly System.Windows.Forms.Timer pulse=new(){Interval=40};
    Engine mp=null!;
    Task<Engine> preparation=null!;
    bool closing,peek,launching,placed;
    string? browseArg;
    bool StripOpen=>peek||prefs.PinStrip;
    readonly Settings prefs=new();
    readonly string settingsFile=Path.Combine(Media.Root,"settings.json");
    readonly bool test,trace=Environment.GetEnvironmentVariable("FRAMEWAY_TRACE")=="1";
    long nextTrace;
    string[] files=[];
    int index=-1, sort, request, version;
    string FileNow=>index<0?"":files[index];
    bool photo=>Media.Photo(FileNow);
    bool loaded,paused,full,hidden,gallery,info,lut,repeat,proxy,slideshow,muted;
    double duration,time,zoom,squeeze=1,speed=1,guide;
    long lastMove,noticeUntil,shownAt,nextStats;
    static long Now=>Environment.TickCount64;
    string notice="",error="",resolution="",proxyStatus="";
    int rotation;
    Rectangle previous;
    FormWindowState prior;
    string? pathPlaying;
    Process? encoding;
    string? partialProxy;
    public Viewer(string[] args){
        test=args.Contains("--test");
        if(!test)try{prefs=JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsFile))??new();}catch{}
        if(prefs.Lut!=""&&!prefs.Luts.Contains(prefs.Lut,StringComparer.OrdinalIgnoreCase))prefs.Luts.Insert(0,prefs.Lut);
        lut=prefs.LutOn;
        // Before the split, a loaded LUT replaced the conversion; keep those settings looking the same.
        prefs.Convert??=prefs.Lut=="";
#if FRAMEWAY_DEV
        Icon=new Icon(Path.Combine(AppContext.BaseDirectory,"Frameway.ico"));
#else
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
#endif
        Text=Media.Name; BackColor=Color.Black; DoubleBuffered=true; KeyPreview=true;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new(1100,735); MinimumSize=new(780,510);
        AllowDrop=true; Controls.Add(screen);
        BuildChrome();
        // Opening a file: start maximized and black, so the small home window never flashes up first.
        // --browse <folder> opens straight into the media explorer. FRAMEWAY_TEST_BOUNDS=x,y,w,h places the
        // window for automated checks (for example off-screen), so tests never cover what you are doing.
        browseArg=args.Length>=2&&args[0]=="--browse"?args[1]:null;
        var bounds=Environment.GetEnvironmentVariable("FRAMEWAY_TEST_BOUNDS")?.Split(",").Select(int.Parse).ToArray();
        if(bounds is {Length:4}){StartPosition=FormStartPosition.Manual;Bounds=new Rectangle(bounds[0],bounds[1],bounds[2],bounds[3]);placed=true;}
        launching=args.Length>0&&!test&&browseArg==null;
        if(launching&&!placed){WindowState=FormWindowState.Maximized;host.Visible=false;}
        int on=1; DwmSetWindowAttribute(Handle,20,ref on,4);
        DragEnter+=(_,e)=>e.Effect=e.Data?.GetDataPresent(DataFormats.FileDrop)==true?DragDropEffects.Copy:DragDropEffects.None;
        DragDrop+=(_,e)=>{if(e.Data?.GetData(DataFormats.FileDrop) is string[] a)Open(a);};
        Shown+=async (_,_)=>{
            var hwnd=screen.Handle;
            preparation=Task.Run(()=>new Engine(hwnd));
            if(args.Length>0&&!test&&!placed&&browseArg==null)WindowState=FormWindowState.Maximized;
            Update();
            if(browseArg!=null){gallery=true;Browse(Directory.Exists(browseArg)?Path.GetFullPath(browseArg):StartFolder());LayoutPlayer();}
            else if(!test&&args.Length!=0)Open(args);
            else if(!test)try{await preparation;}catch(Exception ex){Tell(ex.Message);}
            if(!test||closing)return;
            await InitializePlayer();
            await Test(args[1]);
        };
        FormClosing+=(_,_)=>{
            closing=true;pulse.Stop();DisposeChrome(); if(!test)Save();
            if(mp==null&&preparation!=null)_=preparation.ContinueWith(t=>{if(t.IsCompletedSuccessfully)t.Result.Dispose();});
            CancelEncoding();thumbCancel.Cancel();mp?.Dispose();
        };
    }
    async Task InitializePlayer(){
        var engine=await preparation;
        if(mp!=null||closing)return;
        mp=engine;
        mp.Set("volume",prefs.Volume);
        CaptionStyle();
        mp.Error+=s=>{if(test)Log("Engine: "+s);if(!loaded)error=s;Tell(s);};
        mp.Loaded+=Ready;
        pulse.Tick+=(_,_)=>Tick();pulse.Start();
    }
    void Save(){
        try{File.WriteAllText(settingsFile,JsonSerializer.Serialize(prefs));}catch{Tell("Settings could not be saved");}
    }
    void Tell(string message){notice=message;noticeUntil=Now+2200;Wake();Redraw();}
    void Choose(bool folder=false){
        if(folder){using var d=new FolderBrowserDialog();if(Ask(d)==DialogResult.OK)Open([d.SelectedPath]);}
        else{using var d=new OpenFileDialog{Multiselect=true,Filter="Media files|"+string.Join(";",(Media.Photos+" .mov .mp4 .mkv .avi .webm .m4v .mts .m2ts .wmv .mxf .ts .mpg .mpeg .vob .flv .3gp .ogv .hevc .m2v").Split(' ').Select(x=>"*"+x))+"|All files|*.*"};
            if(Ask(d)==DialogResult.OK)Open(d.FileNames);}
    }
    async void Open(string[] paths,bool exact=false){
        var seq=++request;
        try{
            var target=Path.GetFullPath(paths[0]);
            bool folder=Directory.Exists(target);
            if(!folder&&!File.Exists(target)){Tell("That file is no longer available");return;}
            var fast=!folder&&paths.Length==1&&!exact&&Media.Valid(target);
            if(index<0&&!test&&!placed)WindowState=FormWindowState.Maximized;
            var scan=Task.Run(()=>{
                var items=paths.Length==1&&!exact?Directory.EnumerateFiles(folder?target:Path.GetDirectoryName(target)!).Where(Media.Shown):paths.Select(Path.GetFullPath);
                var a=items.Where(Media.Valid).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                Sort(a);return a;
            });
            await InitializePlayer();
            if(seq!=request||closing)return;
            if(fast){files=[target];version++;Play(0);}
            var list=await scan;
            if(seq!=request||IsDisposed||closing)return;
            if(list.Length==0){Tell("No supported photos or videos here");return;}
            if(fast){
                int i=Array.FindIndex(list,p=>p.Equals(target,StringComparison.OrdinalIgnoreCase));
                if(i>=0){files=list;index=i;version++;Redraw();QueuePreviews();}
                return;
            }
            files=list;version++;
            Play(Math.Max(0,Array.FindIndex(list,p=>p.Equals(target,StringComparison.OrdinalIgnoreCase))));
        }catch(Exception ex){Tell(ex.Message);}
        finally{
            // The startup file didn't open; show the home page so the window isn't left empty.
            if(launching&&index<0&&seq==request){launching=false;LayoutPlayer();}
        }
    }
    void Sort(string[] a){
        if(sort==0)Array.Sort(a,StrCmpLogicalW);
        else{
            var order=sort==1?a.OrderByDescending(File.GetLastWriteTimeUtc).ToArray():a.OrderBy(Path.GetExtension).ThenBy(p=>p).ToArray();
            order.CopyTo(a,0);
        }
    }
    void Resort(int to){
        sort=to;
        if(gallery){Browse(browseDir);return;}
        if(index<0)return;
        var f=FileNow;Sort(files);index=Array.IndexOf(files,f);version++;
        Redraw();
    }
    void Play(int i,bool useProxy=false,double start=0){
        if(i<0||i>=files.Length)return;
        launching=false;captioned=false;
        wanted.Clear();gallery=false;hidden=false;index=i;loaded=false;proxy=useProxy;error="";resolution="";
        duration=time=zoom=rotation=0;shownAt=Now;nextStats=0;lastMove=Now;
        pathPlaying=proxy?ProxyPath:FileNow;
        Text=Path.GetFileName(FileNow)+" – "+Media.Name;
        prefs.Recent.Remove(FileNow);prefs.Recent.Insert(0,FileNow);
        if(prefs.Recent.Count>16)prefs.Recent.RemoveAt(16);
        LayoutPlayer();
        mp.Set("video-zoom",0);mp.Set("video-rotate",0);
        mp.Set("video-pan-x",0);mp.Set("video-pan-y",0);
        mp.Set("video-aspect-override","no");
        mp.Set("image-lut",lut&&!photo?LutFile():"");
        mp.Cmd("loadfile",pathPlaying,"replace","0","start="+start.ToString("0.###"));
        Redraw();
    }
    void Ready(){
        if(mp.Get("path")!=pathPlaying)return;
        mp.Set("pause",gallery?"yes":"no");
        error="";loaded=true;shownAt=Now;duration=mp.Num("duration");
        resolution=mp.Get("width")+" × "+mp.Get("height");
        demanding=mp.Num("width")>=3800&&!photo;
        ApplyAspect();Overlay();if(info)Stats();QueuePreviews();
        captioned=!photo&&File.Exists(CaptionPath(FileNow));LoadCaptions();
        Redraw();
    }
    void Step(int d){
        if(index<0)return;
        var i=index+d;
        if(i>=0&&i<files.Length)Play(i);
        else Tell(i<0?"This is the first item":"This is the last item");
    }
    void Tick(){
        mp.Pump();
        if(loaded){
            paused=mp.Get("pause")=="yes";
            if(!seeking)time=mp.Num("time-pos");
            bool end=!photo?mp.Get("eof-reached")=="yes":slideshow&&Now-shownAt>5000;
            if(end&&!gallery&&!test){
                if(repeat&&!photo){Seek(0);mp.Set("pause","no");}
                else if((photo||prefs.Advance)&&index+1<files.Length)Step(1);
            }
            if(Now>=nextStats){nextStats=Now+800;if(guide>0)Overlay();if(info)Stats();}
            if(prefs.Hide&&!hidden&&!gallery&&!test&&!panning&&Now-lastMove>1800&&Now>noticeUntil&&!menuOpen&&!dialogOpen&&!seeking&&proxyStatus==""&&!OverChrome()){
                peek=false;hidden=true;restingAt=Cursor.Position;LayoutPlayer();
            }
        }
        Peek();
        if(trace&&Now>=nextTrace){nextTrace=Now+250;Log($"{Now} hidden={hidden} idle={Now-lastMove} notice={Now<noticeUntil} menu={menuOpen} seeking={seeking} overChrome={OverChrome()} loaded={loaded} panning={panning} status=\"{status}\"");}
        if(notice!=""&&Now>noticeUntil)notice="";
        Redraw();
        if(!hidden&&index>=0)Fetch();
    }
    void Seek(double s){if(!photo&&loaded)mp.Cmd("seek",Math.Clamp(s,0,duration).ToString("0.###"),"absolute+exact");}
    void Toggle(){
        if(index<0){Choose();return;}
        if(photo){slideshow=!slideshow;shownAt=Now;Tell(slideshow?"Slideshow on · 5 seconds per photo":"Slideshow off");return;}
        if(mp.Get("eof-reached")=="yes"){Seek(0);mp.Set("pause","no");}else mp.Cmd("cycle","pause");
    }
    void Volume(int value){
        prefs.Volume=Math.Clamp(value,0,Media.MaxVolume);mp.Set("volume",prefs.Volume);
        muted=false;mp.Set("mute","no");Wake();Redraw();
    }
    void Star(){
        if(index<0)return;
        if(!prefs.Stars.Remove(FileNow))prefs.Stars.Add(FileNow);
        Save();Redraw();
    }
    // Full screen moves the window to the monitor in one placement call. Going through
    // WindowState=Normal first flashed the small restored window before it stretched out.
    void Full(){
        if(!full){
            prior=WindowState;previous=prior==FormWindowState.Normal?Bounds:RestoreBounds;
            FormBorderStyle=FormBorderStyle.None;
            Place(Screen.FromControl(this).Bounds,1);           // SW_SHOWNORMAL at the monitor bounds
        }else{
            FormBorderStyle=FormBorderStyle.Sizable;
            Place(previous,prior==FormWindowState.Maximized?3:1); // back to maximized or the old window
        }
        full=!full;Wake();LayoutPlayer();
    }
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr h,ref Placement p);
    [StructLayout(LayoutKind.Sequential)] struct Placement {public int Length,Flags,Show,MinX,MinY,MaxX,MaxY,Left,Top,Right,Bottom;}
    void Place(Rectangle r,int show){
        // The restored rectangle is in workspace coordinates, which are offset by any taskbar on the primary monitor's top or left.
        var p=Screen.PrimaryScreen!;int dx=p.WorkingArea.X-p.Bounds.X,dy=p.WorkingArea.Y-p.Bounds.Y;
        var w=new Placement{Length=Marshal.SizeOf<Placement>(),Show=show,MinX=-1,MinY=-1,MaxX=-1,MaxY=-1,Left=r.Left-dx,Top=r.Top-dy,Right=r.Right-dx,Bottom=r.Bottom-dy};
        SetWindowPlacement(Handle,ref w);
    }
    void LayoutPlayer(){
        if(screen==null||host==null)return;
        screen.Bounds=ClientRectangle;
        bool playing=index>=0&&!gallery;
        screen.Visible=playing;
        ShowPage(!playing);
        Caption(playing);
        Pointer(playing&&hidden);
        PlaceChrome();Redraw();
    }
    protected override void OnResize(EventArgs e){base.OnResize(e);LayoutPlayer();}
    protected override void OnMove(EventArgs e){base.OnMove(e);if(index>=0&&screen!=null)PlaceChrome();}
    void Wake(){
        if(trace)Log($"{Now} wake hidden={hidden} from {new System.Diagnostics.StackTrace().GetFrame(1)?.GetMethod()?.Name} cursor={Cursor.Position} resting={restingAt}");
        lastMove=Now;if(hidden){hidden=false;LayoutPlayer();}
    }
    // G, the grid button, and Browse folder on the home page open the media explorer: at the playing
    // clip's folder, or the last folder you used. Leaving it returns to the player, or home.
    void Gallery(){
        peek=false;
        if(gallery){
            gallery=false;
            if(index>=0&&mp!=null&&!photo)mp.Set("pause","no");
            LayoutPlayer();return;
        }
        gallery=true;Wake();
        if(index>=0&&mp!=null)mp.Set("pause","yes");
        Browse(index>=0?Path.GetDirectoryName(FileNow):StartFolder());
        LayoutPlayer();
    }
    // Color is two layers: the conversion (V-Log to Rec.709, the technical step) and a look LUT on top
    // (a creative .cube such as a film look). Either can be off; B turns the whole thing on and off.
    bool Converting=>prefs.Convert!=false;
    string? LookLut=>prefs.Lut!=""&&File.Exists(prefs.Lut)?prefs.Lut:null;
    string ColorName=>string.Join(" + ",new[]{Converting?"V-Log to Rec.709":null,LookLut is {} l?Path.GetFileNameWithoutExtension(l):null}.Where(n=>n!=null));
    // The choice is remembered: it stays on from clip to clip (photos are shown as they are) and across restarts.
    void SetLook(bool active){
        if(active&&!Converting&&LookLut==null)prefs.Convert=true; // nothing chosen yet: start with the conversion
        lut=active;prefs.LutOn=lut;Save();
        mp.Set("image-lut",lut&&!photo?LutFile():"");
        Tell(lut?"Previewing "+ColorName:"Showing original colors");
    }
    // A layer was picked in the Color menu: with both layers off that means original colors.
    void Recolor(){
        if(!Converting&&LookLut==null){SetLook(false);return;}
        SetLook(true);
    }
    // mpv takes a single LUT, so when both layers are on (or the look is below 100%) Frameway bakes them
    // into one: each grid point goes through the conversion, then the look is sampled there (trilinear)
    // and mixed in at the LUT strength. Two files alternate so mpv always sees a new path and reloads.
    readonly Dictionary<string,(string key,int size,double[] min,double[] max,float[] rgb)?> cubes=[];
    int mixTurn;
    (string key,int size,double[] min,double[] max,float[] rgb)? Cube(string path){
        var key=path+"|"+File.GetLastWriteTimeUtc(path).Ticks;
        if(!cubes.TryGetValue(path,out var c)||c?.key!=key&&c!=null)cubes[path]=c=ReadCube(path,key);
        return c;
    }
    string LutFile(){
        var look=LookLut;
        int pct=Math.Clamp(prefs.LutStrength,0,100);
        if(look==null)return Converting?Media.Vlog():"";
        if(!Converting&&pct>=100)return look;
        try{
            if(Cube(look) is not {} l)return look; // a 1D LUT can't be mixed; use it as it is
            var v=Converting?Cube(Media.Vlog()):null;
            int n=v?.size??l.size,N=l.size;
            double s=pct/100d;
            double[] min=v?.min??l.min,max=v?.max??l.max;
            var dir=Path.Combine(Media.Root,"LUT mix");Directory.CreateDirectory(dir);
            var file=Path.Combine(dir,$"mix-{mixTurn++%2}.cube");
            var text=new System.Text.StringBuilder(n*n*n*28);
            text.Append("LUT_3D_SIZE ").Append(n).Append('\n');
            text.Append(FormattableString.Invariant($"DOMAIN_MIN {min[0]} {min[1]} {min[2]}\nDOMAIN_MAX {max[0]} {max[1]} {max[2]}\n"));
            Span<double> from=stackalloc double[3],u=stackalloc double[3];
            Span<int> lo=stackalloc int[3],hi=stackalloc int[3];
            for(int i=0;i<n*n*n;i++){
                int[] at=[i%n,i/n%n,i/(n*n)];
                for(int ch=0;ch<3;ch++){
                    from[ch]=v is {} c?c.rgb[i*3+ch]:min[ch]+(max[ch]-min[ch])*at[ch]/(n-1);
                    double x=Math.Clamp((from[ch]-l.min[ch])/(l.max[ch]-l.min[ch])*(N-1),0,N-1);
                    lo[ch]=(int)x;hi[ch]=Math.Min(lo[ch]+1,N-1);u[ch]=x-lo[ch];
                }
                for(int ch=0;ch<3;ch++){
                    double sample=0;
                    for(int corner=0;corner<8;corner++){
                        int r=(corner&1)!=0?hi[0]:lo[0],g=(corner&2)!=0?hi[1]:lo[1],b=(corner&4)!=0?hi[2]:lo[2];
                        double w=((corner&1)!=0?u[0]:1-u[0])*((corner&2)!=0?u[1]:1-u[1])*((corner&4)!=0?u[2]:1-u[2]);
                        if(w>0)sample+=w*l.rgb[(r+g*N+b*N*N)*3+ch];
                    }
                    text.Append((from[ch]+s*(sample-from[ch])).ToString("0.######",CultureInfo.InvariantCulture)).Append(ch<2?' ':'\n');
                }
            }
            File.WriteAllText(file,text.ToString());
            return file;
        }catch{return look;}
    }
    // Reads a 3D .cube LUT (red changes fastest). 1D LUTs come back null and are used at full strength.
    static (string,int,double[],double[],float[])? ReadCube(string path,string key){
        int size=0;double[] min=[0,0,0],max=[1,1,1];var rgb=new List<float>();
        foreach(var raw in File.ReadLines(path)){
            var line=raw.Trim();
            if(line==""||line[0]=='#'||line.StartsWith("TITLE"))continue;
            var p=line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(p[0]=="LUT_1D_SIZE")return null;
            if(p[0]=="LUT_3D_SIZE"){size=int.Parse(p[1],CultureInfo.InvariantCulture);continue;}
            if(p[0]=="DOMAIN_MIN"){min=p[1..4].Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray();continue;}
            if(p[0]=="DOMAIN_MAX"){max=p[1..4].Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray();continue;}
            if(p.Length<3||char.IsLetter(p[0][0]))continue;
            for(int i=0;i<3;i++)rgb.Add(float.Parse(p[i],CultureInfo.InvariantCulture));
        }
        return size>1&&rgb.Count==size*size*size*3?(key,size,min,max,rgb.ToArray()):null;
    }
    long nextMix;
    void Strength(int pct,bool final){
        pct=Math.Clamp(pct,0,100);
        bool changed=pct!=prefs.LutStrength;
        prefs.LutStrength=pct;
        ApplyAdjust();
        // While dragging, rewrite the mix at most every 120 ms; letting go always lands the exact value.
        if(lut&&!photo&&mp!=null&&(final||changed&&Now>=nextMix)){nextMix=Now+120;mp.Set("image-lut",LutFile());}
        if(final)Save();
    }
    // Takes a LUT off the Color menu; the .cube file itself is left alone. If it was the look in use, the look goes to None.
    void ForgetLut(string path){
        prefs.Luts.RemoveAll(l=>l.Equals(path,StringComparison.OrdinalIgnoreCase));
        if(path.Equals(prefs.Lut,StringComparison.OrdinalIgnoreCase)){prefs.Lut="";if(lut)Recolor();else Save();}
        else Save();
        Tell("Removed "+Path.GetFileNameWithoutExtension(path)+" from the list");
    }
    void UseLut(string path){
        prefs.Luts.RemoveAll(l=>l.Equals(path,StringComparison.OrdinalIgnoreCase));
        if(path!="")prefs.Luts.Insert(0,path);
        if(prefs.Luts.Count>8)prefs.Luts.RemoveRange(8,prefs.Luts.Count-8);
        prefs.Lut=path;Recolor();
    }
    void ApplyAspect(){
        var h=mp.Num("height");
        if(h>0)mp.Set("video-aspect-override",squeeze==1||photo?"no":mp.Num("width")/h*squeeze);
    }
    // Framing guide, drawn by mpv so it stays locked to the picture.
    void Overlay(){
        if(!loaded)return;
        string ass="";
        if(guide>0){
            double w=mp.Num("osd-width"),h=mp.Num("osd-height");
            if(w<1||h<1)return;
            double x=mp.Num("osd-dimensions/ml"),y=mp.Num("osd-dimensions/mt");
            double gw=Math.Min(w-2*x,(h-2*y)*guide),gh=gw/guide;
            int l=(int)((w-gw)/2),t=(int)((h-gh)/2),r=(int)(w-l),b=(int)(h-t);
            var a=UI.Fluent.Accent;
            ass=$@"{{\an7\pos(0,0)\bord0\shad0\1c&H{a.B:X2}{a.G:X2}{a.R:X2}&\p1}}m {l} {t} l {r} {t} {r} {b} {l} {b} {l} {t} m {l+2} {t+2} l {l+2} {b-2} {r-2} {b-2} {r-2} {t+2} {l+2} {t+2}{{\p0}}";
        }
        mp.Cmd("osd-overlay","5","ass-events",ass,Math.Max(1,mp.Num("osd-width")).ToString(),Math.Max(1,mp.Num("osd-height")).ToString(),"1");
    }
    void Stats(){
        if(!loaded)return;
        var rows=new List<(string,string)>{("Resolution",resolution),("Format",mp.Get("video-format").ToUpperInvariant())};
        if(!photo){
            var dec=mp.Get("hwdec-current");
            rows.Add(("Pixel format",mp.Get("video-params/pixelformat")));
            rows.Add(("Frame rate",$"{mp.Num("container-fps"):0.##} fps"));
            rows.Add(("Bitrate",$"{mp.Num("video-bitrate")/1e6:0.0} Mbps"));
            rows.Add(("Decoder",dec is "" or "no"?"Software":"Hardware ("+dec+")"));
            rows.Add(("Dropped frames",$"{mp.Num("frame-drop-count")+mp.Num("decoder-frame-drop-count"):0}"));
        }
        try{
            var file=new FileInfo(FileNow);
            rows.Add(("File size",Bytes(file.Length)));
            if(metaFor!=FileNow){metaFor=FileNow;(taken,place)=photo?PhotoMeta(FileNow):VideoMeta();}
            if(taken is {} t)rows.Add((photo?"Taken":"Recorded",t.ToString("MMM d, yyyy  h:mm tt")));
            else rows.Add(("Modified",file.LastWriteTime.ToString("MMM d, yyyy  h:mm tt")));
            if(place!=null)rows.Add(("Location",place));
        }catch{}
        ui.InfoLabels=string.Join("\n",rows.Select(r=>r.Item1));
        ui.InfoValues=string.Join("\n",rows.Select(r=>r.Item2==""?"–":r.Item2));
        PlaceChrome();
    }
    // When and where the clip or photo was shot, read once per file: videos from their container tags
    // (phones write GPS as ISO 6709, e.g. "+40.7128-074.0060/"), photos from EXIF. Most cameras record no location.
    string metaFor="";
    DateTime? taken;
    string? place;
    (DateTime?,string?) VideoMeta(){
        if(proxy)return (null,null);
        DateTime? when=DateTimeOffset.TryParse(mp.Get("metadata/by-key/creation_time"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var d)&&d.Year>1971?d.LocalDateTime:null;
        string? where=null;
        foreach(var key in new[]{"com.apple.quicktime.location.ISO6709","location","location-eng"}){
            var m=System.Text.RegularExpressions.Regex.Match(mp.Get("metadata/by-key/"+key),@"^([+-]\d+(?:\.\d+)?)([+-]\d+(?:\.\d+)?)");
            if(m.Success){where=Place(double.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture),double.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture));break;}
        }
        return (when,where);
    }
    static (DateTime?,string?) PhotoMeta(string path){
        try{
            using var stream=File.OpenRead(path);
            var frame=System.Windows.Media.Imaging.BitmapDecoder.Create(stream,System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation|System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,
                System.Windows.Media.Imaging.BitmapCacheOption.None).Frames[0];
            if(frame.Metadata is not System.Windows.Media.Imaging.BitmapMetadata meta)return (null,null);
            DateTime? when=null;
            try{if(DateTime.TryParse(meta.DateTaken,out var d))when=d;}catch{}
            string? where=null;
            foreach(var gps in new[]{"/app1/ifd/gps","/ifd/gps"}){
                double? lat=Degrees(Query(meta,gps+"/{ushort=2}")),lon=Degrees(Query(meta,gps+"/{ushort=4}"));
                if(lat==null||lon==null)continue;
                if(Query(meta,gps+"/{ushort=1}") is string ns&&ns.StartsWith('S'))lat=-lat;
                if(Query(meta,gps+"/{ushort=3}") is string ew&&ew.StartsWith('W'))lon=-lon;
                where=Place(lat.Value,lon.Value);break;
            }
            return (when,where);
        }catch{return (null,null);}
    }
    static object? Query(System.Windows.Media.Imaging.BitmapMetadata meta,string q){try{return meta.ContainsQuery(q)?meta.GetQuery(q):null;}catch{return null;}}
    // EXIF stores degrees, minutes and seconds as three rationals; WIC packs each as numerator (low) and denominator (high).
    static double? Degrees(object? value){
        if(value is not ulong[] {Length:3} r)return null;
        double Part(ulong x){double den=x>>32;return den==0?0:(uint)x/den;}
        return Part(r[0])+Part(r[1])/60+Part(r[2])/3600;
    }
    static string? Place(double lat,double lon)=>lat==0&&lon==0?null:
        $"{Math.Abs(lat).ToString("0.0000",CultureInfo.InvariantCulture)}° {(lat<0?"S":"N")}, {Math.Abs(lon).ToString("0.0000",CultureInfo.InvariantCulture)}° {(lon<0?"W":"E")}";
    static string Bytes(long n)=>n>=1L<<30?$"{n/(double)(1L<<30):0.0} GB":n>=1L<<20?$"{n/(double)(1L<<20):0.0} MB":$"{n/1024d:0} KB";
    string ProxyPath=>Path.Combine(Media.Root,Media.Id(FileNow)+".mp4");
    void CancelEncoding(){try{if(encoding is {HasExited:false})encoding.Kill();}catch{}}
    async void Proxy(){
        if(index<0||photo)return;
        if(encoding!=null){CancelEncoding();return;}
        var path=ProxyPath;var original=FileNow;
        if(proxy||File.Exists(path)){Play(index,!proxy,time);return;}
        if(MessageBox.Show(this,"Create a smaller H.264 review copy in "+Media.Root+"?\nThe original stays untouched. The copy uses extra disk space.","Create review proxy",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        partialProxy=path+".part.mp4";
        try{
            proxyStatus="Creating review proxy…";Wake();mp.Set("pause","yes");
            using var p=Media.Run("-nostdin","-loglevel","error","-y","-i",original,"-map","0:v:0","-map","0:a?","-vf","scale=1920:1080:force_original_aspect_ratio=decrease:force_divisible_by=2","-pix_fmt","yuv420p","-c:v","libx264","-preset","veryfast","-crf","20","-c:a","aac",partialProxy);
            encoding=p;
            var err=await p.StandardError.ReadToEndAsync();await p.WaitForExitAsync();
            if(p.ExitCode!=0){Tell(err.Length>0?err:"Proxy creation canceled");return;}
            File.Move(partialProxy,path,true);
            if(FileNow==original)Play(index,true,time);else Tell("Review proxy ready");
        }catch(Exception ex){Tell(ex.Message);}
        finally{encoding=null;proxyStatus="";try{File.Delete(partialProxy);}catch{}}
    }
}
