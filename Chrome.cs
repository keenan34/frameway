using System.Windows.Forms.Integration;
using System.Windows.Media.Animation;
using Frameway.UI;
namespace Frameway;

// The Fluent chrome: glass overlays during playback, home and gallery pages otherwise.
partial class Viewer {
    readonly PlayerState ui=new();
    Overlay? dock,strip,toast,card,tune;
    ElementHost host=null!;
    HomeView home=null!;
    GalleryView? galleryView;
    readonly List<Shot> stripShots=[];
    readonly Dictionary<string,Shot> galleryShots=new(StringComparer.OrdinalIgnoreCase);
    string stripKey="",status="";

    bool adjusting;
    double exposure;
    int contrast,saturation;
    bool pointerHidden;
    float Dpi=>DeviceDpi/96f;
    int Px(double dip)=>(int)Math.Round(dip*Dpi);
    bool floating=>index>=0&&!gallery&&!editing&&!hidden&&!closing&&Visible&&WindowState!=FormWindowState.Minimized;
    int IslandWidth=>Math.Max(Px(360),Math.Min(ClientSize.Width-Px(48),Px(960)));
    int StripCount=>Math.Max(1,(int)((IslandWidth/Dpi-16)/94));
    IEnumerable<Overlay> Chrome=>new[]{dock,strip,toast,card,tune}.OfType<Overlay>();

    void BuildChrome(){
        ui.Act=Act;
        ui.Pick=i=>{Wake();Play(i);};
        ui.WantFile=WantFile;
        ui.Browse=d=>Browse(d);
        ui.WantFolder=FillCover;
        ui.PickBrowsed=PlayBrowsed;
        ui.TileWidth=prefs.TileWidth;
        ui.TileSized=(w,final)=>{prefs.TileWidth=w;if(final)Save();};
        ui.Open=p=>Open(p);
        ui.Seek=Scrub;
        ui.Volume=f=>Volume((int)Math.Round(f*Media.MaxVolume));
        ui.Adjust=(name,f)=>{
            Wake();
            if(name.StartsWith("strength")){Strength((int)Math.Round(f*100),name=="strength-done");return;}
            if(name=="exposure")exposure=Math.Round((f*6-3)*3)/3;
            else if(name=="contrast")contrast=(int)Math.Round(f*100-50);
            else saturation=(int)Math.Round(f*200-100);
            ApplyAdjust();
        };
        home=new HomeView{DataContext=ui};
        host=new ElementHost{Dock=DockStyle.Fill,Child=home,BackColor=Color.FromArgb(0x20,0x20,0x20)};
        Controls.Add(host);host.BringToFront();
        Fluent.Glass(prefs.Glass);
        Fluent.AccentChanged+=()=>{if(guide>0)Overlay();};
        Recent();
    }
    void EnsureChrome(){
        if(dock!=null)return;
        var h=Handle;
        Overlay Make(System.Windows.FrameworkElement view,double travel){
            view.DataContext=ui;
            var o=new Overlay(h,view,travel){Glass=prefs.Glass};
            o.Touched+=()=>lastMove=Now;
            o.Wheeled+=Wheel;
            return o;
        }
        var transport=new TransportView();
        transport.Timeline.Label=f=>Clock(f*duration);
        transport.Volume.Label=f=>$"Volume {Math.Round(f*Media.MaxVolume)}%";
        dock=Make(transport,8);
        strip=Make(new StripView(),12);
        toast=Make(new ToastView(),6);
        card=Make(new InfoView(),0);
        tune=Make(new AdjustView(),8);
    }
    void DisposeChrome(){foreach(var o in Chrome)o.Close();}
    void ApplyGlass(){
        Fluent.Glass(prefs.Glass);
        foreach(var o in Chrome)o.Glass=prefs.Glass;
    }

    // Lays the cards out in physical pixels, then shows or hides each with Fluent motion.
    void PlaceChrome(){
        if(closing||IsDisposed||!IsHandleCreated)return;
        EnsureChrome();
        if(!Visible||WindowState==FormWindowState.Minimized){foreach(var o in Chrome)o.Conceal(true);return;}
        var c=ClientSize;
        int w=IslandWidth,x=(c.Width-w)/2;
        int dockH=Px(122),dockY=c.Height-Px(16)-dockH;
        int stripH=Px(66),stripY=dockY-Px(8)-stripH;
        int above=StripOpen?stripY:dockY;
        Rectangle At(int x,int y,int w,int h)=>RectangleToScreen(new Rectangle(x,y,w,h));
        dock!.Place(At(x,dockY,w,dockH));
        // The strip hugs its thumbnails: 94 DIP per tile plus the 8 DIP inset and border on each side.
        int tiles=Math.Max(1,Math.Min(files.Length,StripCount));
        int sw=Math.Min(w,Px(tiles*94+18));
        strip!.Place(At((c.Width-sw)/2,stripY,sw,stripH));
        var i=card!.Desired();
        card.Place(At(Px(16),Px(16),Px(i.Width),Px(i.Height)));
        var a=tune!.Desired();
        int aw=Px(a.Width),ah=Px(a.Height);
        tune.Place(At(x+w-aw,above-Px(8)-ah,aw,ah));

        bool f=floating,item=index>=0&&!gallery&&!editing&&!closing;
        // Captions sit just above the controls (and the clip strip when it is open) while they show,
        // and drop back down when they hide. mpv measures subtitle margins on a 720-line scale.
        int clear=c.Height-(f&&StripOpen?stripY:dockY)+Px(16);
        int lift=c.Height>0?(f?clear*720/c.Height:30):30;
        if(mp!=null&&lift!=captionLift){captionLift=lift;mp.Set("sub-margin-y",lift);}
        Display(dock,f);Display(strip,f&&StripOpen);
        Display(card,info&&item);
        Display(tune,adjusting&&item);
        // Only size the message card while it has something to say, so it never lingers as an empty chip.
        if(f&&status!=""){
            var t=toast!.Desired();
            int tw=Math.Min(w,Px(t.Width)),th=Px(t.Height);
            toast.Place(At((c.Width-tw)/2,above-Px(8)-th,tw,th));
            toast.Reveal();
        }else toast!.Conceal();
    }
    static void Display(Overlay? o,bool on){if(o==null)return;if(on)o.Reveal();else o.Conceal();}
    bool OverChrome()=>Chrome.Any(o=>o.Showing&&o.IsMouseOver);

    // The filmstrip unfolds after a short dwell at the bottom edge or on the controls, then stays
    // with the controls until they hide, so using a menu or the Adjust panel never takes the clips away.
    // The strip only comes up from the clips button (or T) and the scroll wheel; once the
    // controls hide, a strip that came up from scrolling folds away with them.
    void Peek(){
        if(!floating)peek=false;
    }

    // Pushes player state into the views. Property setters ignore unchanged values, so this is cheap.
    void Redraw(){
        ui.Title=index<0?"":Path.GetFileName(FileNow);
        ui.Counter=index<0?"":$"{index+1} of {files.Length}";
        ui.Gallery=gallery;
        ui.Photo=photo;
        bool running=photo?slideshow:loaded&&!paused;
        ui.PlayGlyph=running?"\uE769":"\uE768";
        ui.PlayHint=photo?(slideshow?"Stop slideshow  (Space)":"Start slideshow  (Space)"):running?"Pause  (Space)":"Play  (Space)";
        ui.Starred=index>=0&&prefs.Stars.Contains(FileNow);
        ui.StarGlyph=ui.Starred?"\uE735":"\uE734";
        ui.LutOn=lut;
        ui.LookOn=lut&&prefs.Lut!="";
        ui.Tools=guide>0||squeeze!=1;
        ui.AdjustOn=adjusting||Adjusted;
        ui.CaptionsOn=HasCaptions&&prefs.Captions||captionCancel!=null;
        ui.Info=info;
        ui.Pinned=StripOpen;
        ui.Proxy=proxy;
        ui.FullGlyph=full?"\uE73F":"\uE740";
        ui.FullHint=full?"Exit full screen  (Enter)":"Full screen  (Enter)";
        int v=prefs.Volume;
        ui.VolumeGlyph=muted||v==0?"\uE74F":v<34?"\uE993":v<67?"\uE994":"\uE995";
        ui.Level=v/(double)Media.MaxVolume;
        ui.Speed=$"{speed:0.##}×";
        ui.SpeedOn=speed!=1;
        if(!seeking){ui.Position=duration>0?Math.Clamp(time/duration,0,1):0;ui.Elapsed=Clock(time);}
        ui.Total=Clock(duration);
        ui.Caption=resolution==""?"Photo":"Photo  ·  "+resolution;
        var s=Clean(notice!=""?notice:proxyStatus!=""?proxyStatus:captionStatus!=""?captionStatus:error!=""?error:index>=0&&!loaded&&Now-shownAt>600?"Opening…":"");
        ui.Notice=s;
        if(s!=status){status=s;PlaceChrome();}
        SyncStrip();
    }
    // Engine messages can arrive multi-line or with control characters; show one readable line.
    static string Clean(string s){
        var line=s.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).FirstOrDefault()??"";
        return new string(line.Where(ch=>!char.IsControl(ch)).ToArray()).Trim();
    }
    static string Clock(double t){
        var s=TimeSpan.FromSeconds(Math.Max(0,t));
        return s.TotalHours>=1?$"{(int)s.TotalHours}:{s.Minutes:00}:{s.Seconds:00}":$"{s.Minutes}:{s.Seconds:00}";
    }

    Shot MakeShot(int i){
        var f=files[i];
        return new Shot(i,f,!Media.Photo(f)){Image=cache.GetValueOrDefault(f),Starred=prefs.Stars.Contains(f)};
    }
    void SyncStrip(){
        if(index<0||files.Length==0)return;
        int count=Math.Min(files.Length,StripCount);
        int start=Math.Clamp(index-count/2,0,Math.Max(0,files.Length-count));
        var key=$"{version}:{start}:{count}";
        if(key!=stripKey){
            stripKey=key;stripShots.Clear();
            for(int i=start;i<start+count;i++)stripShots.Add(MakeShot(i));
            ui.Strip=stripShots.ToArray();
            PlaceChrome();
        }
        foreach(var s in stripShots){s.Current=s.Index==index;s.Starred=prefs.Stars.Contains(s.Path);}
    }
    // ── Media explorer ──
    // browseDir is the folder on screen (null for This PC); browseFiles are its photos and videos,
    // which become the playlist when you pick one.
    string? browseDir;
    string[] browseFiles=[];
    int browseSeq;
    // Type filter: "" for everything, "video", "photo", or one extension such as ".mov". It stays while you
    // move between folders (and narrows the playlist too), and resets when Frameway restarts.
    string browseFilter="";
    (string ext,int count)[] browseKinds=[];
    bool Shows(string file)=>browseFilter switch{"" =>true,"video"=>!Media.Photo(file),"photo"=>Media.Photo(file),
        _=>Path.GetExtension(file).Equals(browseFilter,StringComparison.OrdinalIgnoreCase)};
    string FilterName=>browseFilter switch{"" =>"All types","video"=>"Videos","photo"=>"Photos",_=>browseFilter.TrimStart('.').ToUpperInvariant()};
    void FilterMenu(System.Windows.UIElement? at){
        if(browseDir==null)return;
        int photos=browseKinds.Where(k=>Media.Photo(k.ext)).Sum(k=>k.count),videos=browseKinds.Sum(k=>k.count)-photos;
        var m=new Flyout().Header("Show");
        m.Item("All types",()=>Filter(""),browseFilter=="");
        m.Item($"Videos  ({videos})",()=>Filter("video"),browseFilter=="video");
        m.Item($"Photos  ({photos})",()=>Filter("photo"),browseFilter=="photo");
        var kinds=browseKinds.ToList();
        if(browseFilter.StartsWith('.')&&!kinds.Any(k=>k.ext==browseFilter))kinds.Add((browseFilter,0));
        if(kinds.Count>1||browseFilter.StartsWith('.')){
            m.Separator().Header("File type");
            foreach(var (ext,count) in kinds)m.Item($"{ext.TrimStart('.').ToUpperInvariant()}  ({count})",()=>Filter(ext),browseFilter==ext);
        }
        ShowMenu(m,at);
    }
    void Filter(string to){browseFilter=to;Browse(browseDir);}
    readonly Dictionary<string,List<(FolderCard card,int slot)>> covers=new(StringComparer.OrdinalIgnoreCase);
    static string DriveName(string root){
        try{
            var d=new DriveInfo(root);var letter=d.Name.TrimEnd('\\');
            var label=d.IsReady&&d.VolumeLabel!=""?d.VolumeLabel:d.DriveType switch{DriveType.Removable=>"USB drive",DriveType.Network=>"Network drive",DriveType.CDRom=>"Disc",_=>"Local Disk"};
            return $"{label} ({letter})";
        }catch{return root;}
    }
    static bool ShownFolder(DirectoryInfo d){
        try{return (d.Attributes&(FileAttributes.Hidden|FileAttributes.System))==0||d.Parent==null;}catch{return false;}
    }
    static string Sized(long bytes)=>bytes>=1L<<40?$"{bytes/(double)(1L<<40):0.#} TB":$"{bytes/(double)(1L<<30):0} GB";
    async void Browse(string? dir){
        int seq=++browseSeq;
        galleryView??=new GalleryView{DataContext=ui};
        browseDir=dir;
        // Path trail: This PC, the drive, then each parent folder. The current folder is the title.
        var crumbs=new List<Crumb>();
        if(dir!=null){
            crumbs.Add(new Crumb("This PC",null));
            var parts=new List<DirectoryInfo>();
            for(var d=new DirectoryInfo(dir).Parent;d!=null;d=d.Parent)parts.Insert(0,d);
            foreach(var p in parts)crumbs.Add(new Crumb(p.Parent==null?DriveName(p.FullName):p.Name,p.FullName));
        }
        ui.Crumbs=crumbs.ToArray();
        ui.Folder=dir==null?"This PC":new DirectoryInfo(dir).Parent==null?DriveName(dir):Path.GetFileName(dir.TrimEnd('\\'));
        ui.CanUp=dir!=null;
        ui.BackHint=index>=0?"Back to player  (Esc)":"Home  (Esc)";
        ui.SortLabel=new[]{"Name","Date modified","Type"}[sort];
        ui.FilterLabel=FilterName;
        ui.Count="";
        ForgetFailedPreviews();
        var (dirs,media)=await Task.Run(()=>Listing(dir));
        if(seq!=browseSeq||closing)return;
        browseKinds=media.GroupBy(f=>Path.GetExtension(f).ToLowerInvariant()).Select(g=>(g.Key,g.Count()))
            .OrderByDescending(k=>k.Item2).ThenBy(k=>k.Key).ToArray();
        int total=media.Length;
        media=media.Where(Shows).ToArray();
        browseFiles=media;
        galleryShots.Clear();covers.Clear();wanted.Clear();
        var shots=new Shot[media.Length];
        for(int i=0;i<media.Length;i++){
            var f=media[i];
            shots[i]=new Shot(i,f,!Media.Photo(f)){Image=cache.GetValueOrDefault(f),Starred=prefs.Stars.Contains(f),Current=f.Equals(FileNow,StringComparison.OrdinalIgnoreCase)};
            galleryShots[f]=shots[i];
        }
        int clips=media.Length,folders=dirs.Length;
        string items=clips==total?(clips==1?"1 item":$"{clips} items"):$"{clips} of {total} items";
        ui.Count=dir==null?(folders==1?"1 drive":$"{folders} drives")
            :string.Join("  ·  ",new[]{clips>0||total>0?items:null,folders>0?(folders==1?"1 folder":$"{folders} folders"):null}.Where(s=>s!=null));
        if(trace)Log($"{Now} browse {dir} folders={dirs.Length} files={media.Length} viewWidth={galleryView.ActualWidth}");
        galleryView.Load(dirs,shots,Array.FindIndex(media,f=>f.Equals(FileNow,StringComparison.OrdinalIgnoreCase)),
            total>0&&clips==0?$"No {(browseFilter.StartsWith('.')?FilterName+" files":FilterName.ToLowerInvariant())} in this folder. Set the filter to All types to see everything.":"Nothing to show here. Open a folder above, or go up a level.");
        // Start on the top of the folder right away rather than waiting for tiles to report in.
        // The queue serves the newest request first, so these go in bottom-up; tiles you scroll to jump ahead.
        for(int i=Math.Min(media.Length,120)-1;i>=0;i--)if(shots[i].Waiting)WantFile(media[i]);
        for(int i=Math.Min(dirs.Length,24)-1;i>=0;i--)if(!dirs[i].Requested){dirs[i].Requested=true;FillCover(dirs[i]);}
    }
    (FolderCard[] dirs,string[] media) Listing(string? dir){
        if(dir==null){
            var drives=DriveInfo.GetDrives().Where(d=>{try{return d.IsReady;}catch{return false;}})
                .Select(d=>new FolderCard(d.RootDirectory.FullName,DriveName(d.Name),true,$"{Sized(d.AvailableFreeSpace)} free")).ToArray();
            return (drives,[]);
        }
        try{
            var info=new DirectoryInfo(dir);
            var subs=info.EnumerateDirectories().Where(ShownFolder).Select(d=>d.FullName).ToArray();
            Array.Sort(subs,StrCmpLogicalW);
            var media=Directory.EnumerateFiles(dir).Where(Media.Valid).Where(Media.Shown).ToArray();
            Sort(media);
            return (subs.Select(s=>new FolderCard(s,Path.GetFileName(s),false)).ToArray(),media);
        }catch(Exception ex){BeginInvoke(()=>Tell("Can't open this folder: "+ex.Message));return ([],[]);}
    }
    // A folder tile came into view: count what is inside and request its first four thumbnails.
    async void FillCover(FolderCard card){
        if(card.Drive)return;
        int seq=browseSeq;
        var (items,dirs,first)=await Task.Run(()=>{
            try{
                var m=Directory.EnumerateFiles(card.Path).Where(Media.Valid).Where(Media.Shown).ToArray();
                Array.Sort(m,StrCmpLogicalW);
                int d=0;try{d=new DirectoryInfo(card.Path).EnumerateDirectories().Count(ShownFolder);}catch{}
                return (m.Length,d,m.Take(4).ToArray());
            }catch{return (0,0,Array.Empty<string>());}
        });
        if(seq!=browseSeq||closing)return;
        card.Detail=items>0?items.ToString():dirs>0?(dirs==1?"1 folder":$"{dirs} folders"):"Empty";
        card.HasMedia=first.Length>0;
        for(int k=0;k<first.Length;k++){
            var f=first[k];
            if(cache.TryGetValue(f,out var art)){card.Cover(k,art);continue;}
            if(!covers.TryGetValue(f,out var list))covers[f]=list=[];
            list.Add((card,k));
            WantFile(f);
        }
    }
    // Picking a clip in the explorer plays it, with the folder being browsed as the playlist.
    async void PlayBrowsed(int i){
        if(i<0||i>=browseFiles.Length)return;
        Wake();
        if(index<0&&!test&&!placed)WindowState=FormWindowState.Maximized;
        await InitializePlayer();
        if(closing)return;
        if(!ReferenceEquals(files,browseFiles)){files=browseFiles;version++;}
        Play(i);
    }
    void GoUp(){
        if(browseDir==null)return;
        var parent=new DirectoryInfo(browseDir).Parent;
        Browse(parent?.FullName);
    }
    string StartFolder(){
        foreach(var r in prefs.Recent){var d=Path.GetDirectoryName(r);if(d!=null&&Directory.Exists(d))return d;}
        return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    }
    // Thumbnail arrived: hand it to whichever strip tile, explorer tile or folder cover shows that file.
    void Apply(string path,System.Windows.Media.ImageSource? art){
        foreach(var s in stripShots)if(s.Path.Equals(path,StringComparison.OrdinalIgnoreCase))s.Image=art;
        if(galleryShots.TryGetValue(path,out var g))g.Image=art;
        if(covers.Remove(path,out var list))foreach(var (card,slot) in list)card.Cover(slot,art);
        editView?.Thumbnail(path,art);
    }
    void Recent()=>ui.Recent=prefs.Recent.Take(6).Select(p=>new RecentItem(p,Path.GetFileName(p),Path.GetDirectoryName(p)??"",Media.Photo(p)?"\uE91B":"\uE714")).ToArray();

    void ShowPage(bool on){
        if(!on||launching&&index<0){if(host.Visible)host.Visible=false;return;}
        System.Windows.FrameworkElement page=editing&&editView!=null?editView:gallery&&galleryView!=null?galleryView:home;
        if(index<0)Recent();
        bool fresh=host.Child!=page||!host.Visible;
        if(host.Child!=page)host.Child=page;
        if(!host.Visible){host.Visible=true;host.BringToFront();}
        if(fresh&&!test){
            var scale=new System.Windows.Media.ScaleTransform(.985,.985);
            page.RenderTransformOrigin=new System.Windows.Point(.5,.5);
            page.RenderTransform=scale;
            var grow=new DoubleAnimation(1,Motion.Enter){EasingFunction=Motion.Decelerate};
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,grow);
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,grow);
            page.BeginAnimation(System.Windows.UIElement.OpacityProperty,new DoubleAnimation(0,1,Motion.Enter){EasingFunction=Motion.Decelerate});
        }
    }
    // Black caption bar while playing so it melts into the letterbox; default otherwise.
    void Caption(bool playing){
        if(!IsHandleCreated)return;
        int c=playing?0:unchecked((int)0xFFFFFFFF);
        DwmSetWindowAttribute(Handle,35,ref c,4);
    }
    // Cursor.Hide counts for every window on this thread, the file pickers included, so a dialog
    // shows the pointer and holds off auto-hide until it closes.
    bool dialogOpen;
    DialogResult Ask(CommonDialog d){
        dialogOpen=true;Wake();Pointer(false);
        try{return d.ShowDialog(this);}
        finally{dialogOpen=false;lastMove=Now;}
    }
    void Pointer(bool hide){
        if(dialogOpen)hide=false;
        if(hide==pointerHidden)return;
        pointerHidden=hide;
        if(hide)Cursor.Hide();else Cursor.Show();
    }

    void Act(string name,System.Windows.UIElement? at){
        Wake();
        switch(name){
            case "gallery":Gallery();break;
            case "star":Star();break;
            case "tools":CameraMenu(at);break;
            case "lut":if(index>=0)SetLook(!lut);break;
            case "captions":Captions();break;
            case "caption-style":CaptionMenu(at);break;
            case "info":ToggleInfo();break;
            case "more":MenuList(at);break;
            case "mute":Mute();break;
            case "speed":SpeedMenu(at);break;
            case "prev":Step(-1);break;
            case "back":Frame(false);break;
            case "back5":Seek(time-5);break;
            case "fwd5":Seek(time+5);break;
            case "play":Toggle();break;
            case "fwd":Frame(true);break;
            case "next":Step(1);break;
            case "shot":Snapshot();break;
            case "options":Playback(at);break;
            case "pin":Strip();break;
            case "full":Full();break;
            case "open":Choose();break;
            case "folder":if(!gallery)Gallery();break;
            case "up":GoUp();break;
            case "sort":Resort((sort+1)%3);break;
            case "edit":Edit();break;
            case "rotate":Rotate();break;
            case "filter":FilterMenu(at);break;
            case "adjust":ToggleAdjust();break;
            case "adjust-reset":exposure=0;contrast=saturation=0;Strength(100,true);ApplyAdjust();break;
        }
        Redraw();
    }

    // Exposure rides on mpv's brightness, which offsets the encoded signal before color conversion.
    // On log footage that offset is an exposure change: V-Log spends about 0.0727 of its range per stop.
    const double LogStop=7.27;
    bool Adjusted=>exposure!=0||contrast!=0||saturation!=0||prefs.LutStrength!=100;
    void ApplyAdjust(){
        exposure=Math.Clamp(exposure,-3,3);
        if(mp!=null){
            mp.Set("brightness",(int)Math.Clamp(Math.Round(exposure*LogStop),-100,100));
            mp.Set("contrast",contrast);
            mp.Set("saturation",saturation);
        }
        ui.ExposureLevel=(exposure+3)/6;
        ui.ContrastLevel=(contrast+50)/100d;
        ui.SaturationLevel=(saturation+100)/200d;
        ui.ExposureText=Stops(exposure);
        ui.ContrastText=contrast==0?"0":contrast.ToString("+0;−0");
        ui.SaturationText=saturation==0?"0":saturation.ToString("+0;−0");
        ui.StrengthLevel=prefs.LutStrength/100d;
        ui.StrengthText=prefs.LutStrength+"%";
        ui.Adjusted=Adjusted;
        Redraw();
    }
    static string Stops(double s){
        if(Math.Abs(s)<.01)return "0 EV";
        int thirds=(int)Math.Round(Math.Abs(s)*3),whole=thirds/3,part=thirds%3;
        return (s<0?"−":"+")+(whole>0?whole.ToString():"")+(part==1?"⅓":part==2?"⅔":"")+" EV";
    }
    void Nudge(int thirds){
        if(index<0||gallery)return;
        exposure=Math.Round(exposure*3+thirds)/3;
        ApplyAdjust();
        Tell("Exposure "+Stops(exposure));
    }
    void ToggleAdjust(){
        if(index<0)return;
        adjusting=!adjusting;Wake();PlaceChrome();Redraw();
    }
    // Dragging the timeline seeks to keyframes for speed, then lands exactly on release.
    void Scrub(double f,bool final){
        if(photo||!loaded||duration<=0)return;
        Wake();
        seeking=!final;
        time=f*duration;
        ui.Position=f;ui.Elapsed=Clock(time);
        mp.Cmd("seek",time.ToString("0.###"),final?"absolute+exact":"absolute+keyframes");
    }
    void WantFile(string f){
        if(trace)Log($"{Now} want {Path.GetFileName(f)} cached={cache.ContainsKey(f)} inflight={inflight.Contains(f)} queue={wanted.Count}");
        if(cache.ContainsKey(f)||inflight.Contains(f))return;
        wanted.Remove(f);wanted.Add(f);
        if(wanted.Count>240)wanted.RemoveAt(0);
        Fetch();
    }
}
