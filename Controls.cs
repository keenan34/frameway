using System.Diagnostics;
using Frameway.UI;
namespace Frameway;
partial class Viewer {
    Point mouse=new(-1,-1),origin;
    bool seeking,menuOpen,panning;
    double panX,panY;
    // A second click on the button that opened a menu closes it. That click first dismisses the
    // menu (WPF reports Closed only afterwards, sometimes later still), then reaches the button,
    // so "this button's menu is open or only just closed" means close, not reopen.
    Flyout? menuNow;
    System.Windows.UIElement? menuFrom;
    bool menuDone=true;
    long menuClosedAt;
    void ShowMenu(Flyout m,System.Windows.UIElement? at){
        if(at!=null&&at==menuFrom&&(!menuDone||Now-menuClosedAt<400)){
            menuNow?.Close();menuNow=null;menuFrom=null;menuDone=true;menuOpen=false;Wake();Redraw();
            return;
        }
        menuOpen=true;Wake();
        menuNow=m;menuFrom=at;menuDone=false;
        m.Open(at,()=>{
            if(menuNow==m){menuDone=true;menuClosedAt=Now;menuOpen=false;}
            Wake();Redraw();
        });
    }
    void MenuList(System.Windows.UIElement? at=null){
        var m=new Flyout();
        m.Item("Open files…",()=>Choose(),keys:"Ctrl+O");
        m.Item("Open folder…",()=>Choose(true));
        m.Item("Favorites",()=>{
            var a=prefs.Stars.Where(File.Exists).ToArray();
            if(a.Length>0)Open(a,true);else Tell("No favorites yet. Press F to add the current item.");
        });
        if(index>=0){
            m.Item("Show in File Explorer",()=>Process.Start("explorer.exe","/select,\""+FileNow+"\""));
            m.Separator().Header("Sort by");
            string[] orders=["Name","Date modified","Type"];
            for(int i=0;i<orders.Length;i++){int to=i;m.Item(orders[i],()=>Resort(to),sort==i);}
        }
        var recent=prefs.Recent.Where(f=>f!=FileNow).Take(5).ToArray();
        if(recent.Length>0){
            m.Separator().Header("Recent");
            foreach(var f in recent)m.Item(Path.GetFileName(f),()=>Open([f]));
        }
        m.Separator();
        m.Item("Always on top",()=>TopMost=!TopMost,TopMost);
        m.Item("Hide controls while playing",()=>prefs.Hide=!prefs.Hide,prefs.Hide);
        m.Item("Blur behind controls",()=>{prefs.Glass=!prefs.Glass;ApplyGlass();Save();},prefs.Glass);
        m.Separator();
        m.Item("Default apps…",()=>Process.Start(new ProcessStartInfo("ms-settings:defaultapps"){UseShellExecute=true}));
        m.Item("Keyboard shortcuts",ShowShortcuts);
        ShowMenu(m,at);
    }
    void CameraMenu(System.Windows.UIElement? at=null){
        if(index<0)return;
        // Two layers, each its own group: picking one keeps the menu open so looks can be compared.
        var m=new Flyout().Header("Conversion");
        m.Choice("convert","None (as shot)",()=>{prefs.Convert=false;Recolor();},!Converting);
        m.Choice("convert","V-Log to Rec.709",()=>{prefs.Convert=true;Recolor();},Converting);
        m.Separator().Header("Look LUT");
        m.Choice("look","None",()=>{prefs.Lut="";Recolor();},LookLut==null);
        foreach(var cube in prefs.Luts.Where(File.Exists).ToArray())
            m.Removable("look",Path.GetFileNameWithoutExtension(cube),()=>UseLut(cube),cube.Equals(LookLut,StringComparison.OrdinalIgnoreCase),
                "Remove from this list (the file stays on your PC)",()=>ForgetLut(cube));
        m.Item("Load .cube LUT…",()=>{
            using var d=new OpenFileDialog{Filter="3D LUT|*.cube"};
            if(Ask(d)==DialogResult.OK)UseLut(d.FileName);
        });
        m.Separator();
        m.Item("Compare with original",()=>SetLook(!lut),!lut,keys:"B");
        m.Item("Exposure, contrast, saturation and LUT strength…",ToggleAdjust,adjusting,keys:"A");
        m.Separator().Header("Framing guide");
        foreach(var (name,ratio) in new[]{("None",0d),("16:9",16/9d),("9:16",9/16d),("4:5",.8),("2.39:1",2.39)})
            m.Item(name,()=>{guide=ratio;Overlay();},guide==ratio);
        m.Separator().Header("Anamorphic desqueeze");
        foreach(double f in new[]{1,1.33,1.5,1.8,2})m.Item(f==1?"None":f+"×",()=>{squeeze=f;ApplyAspect();},squeeze==f);
        m.Separator();
        m.Item("Rotate 90°",()=>Rotate(),keys:"R");
        m.Item("Fit to window",()=>Zoom(0),keys:"0");
        ShowMenu(m,at);
    }
    void Playback(System.Windows.UIElement? at=null){
        var m=new Flyout();
        m.Item("Play next video automatically",()=>prefs.Advance=!prefs.Advance,prefs.Advance);
        m.Item("Repeat video",()=>repeat=!repeat,repeat);
        m.Item("Photo slideshow",()=>{slideshow=!slideshow;shownAt=Now;},slideshow);
        if(!photo||encoding!=null)m.Item(encoding!=null?"Cancel proxy creation":proxy?"Return to original":File.Exists(ProxyPath)?"Play review proxy":"Create review proxy…",Proxy);
        m.Item("Save frame as JPEG…",Snapshot,keys:"S");
        if(!photo){
            m.Separator().Header("Captions (AI, made on this PC)");
            if(captionCancel!=null)m.Item("Stop making captions",CancelCaptions);
            else if(HasCaptions){m.Item("Show captions",Captions,prefs.Captions,keys:"C");m.Item("Edit this caption…",EditCaption);m.Item("Edit captions file…",EditCaptionFile);m.Item("Remake captions",()=>MakeCaptions(true));}
            else m.Item("Make captions",Captions,keys:"C");
            m.Item("Caption style…",()=>BeginInvoke(()=>CaptionMenu()));
        }
        if(mp==null||photo){ShowMenu(m,at);return;}
        var audio=new List<(string,string,bool)>();var subs=new List<(string,string,bool)>();
        for(int i=0;i<mp.Num("track-list/count");i++){
            var k="track-list/"+i+"/";string type=mp.Get(k+"type"),id=mp.Get(k+"id");
            var label=(mp.Get(k+"lang")+" "+mp.Get(k+"title")).Trim();
            if(label=="")label="Track "+id;
            if(type=="audio")audio.Add((id,label,mp.Get(k+"selected")=="yes"));
            if(type=="sub")subs.Add((id,label,mp.Get(k+"selected")=="yes"));
        }
        if(audio.Count>1){
            m.Separator().Header("Audio");
            foreach(var (id,label,on) in audio)m.Item(label,()=>mp.Set("aid",id),on);
        }
        m.Separator().Header("Subtitles");
        m.Item("Off",()=>mp.Set("sid","no"),!subs.Any(s=>s.Item3));
        foreach(var (id,label,on) in subs)m.Item(label,()=>mp.Set("sid",id),on);
        m.Item("Load subtitles…",()=>{
            using var d=new OpenFileDialog{Filter="Subtitles|*.srt;*.ass;*.vtt;*.ssa;*.sub"};
            if(Ask(d)==DialogResult.OK)mp.Cmd("sub-add",d.FileName,"select");
        });
        ShowMenu(m,at);
    }
    void SpeedMenu(System.Windows.UIElement? at=null){
        var m=new Flyout();
        foreach(double s in new[]{.1,.25,.5,.75,1,1.25,1.5,2,3,4})m.Item(s==1?"Normal":s+"×",()=>{mp.Set("speed",s);speed=s;Redraw();},speed==s);
        ShowMenu(m,at);
    }
    void ShowShortcuts(){
        var r=RectangleToScreen(ClientRectangle);float s=Dpi;
        // Open after the menu has closed, so the menu handing focus back cannot dismiss the dialog.
        BeginInvoke(()=>new Shortcuts(Handle,new System.Windows.Rect(r.X/s,r.Y/s,r.Width/s,r.Height/s)).Show());
    }
    void ToggleInfo(){info=!info;if(info)Stats();PlaceChrome();Redraw();}
    // The clips button (and T) shows the strip and keeps it with the controls; pressing it again hides it.
    void Strip(){if(StripOpen){prefs.PinStrip=false;peek=false;}else prefs.PinStrip=true;PlaceChrome();Redraw();}
    // The turn stays for the next photos and videos until you turn it back (R four times, or Shift+R).
    void Rotate(int by=90){rotation=((rotation+by)%360+360)%360;mp.Set("video-rotate",rotation);Tell(rotation==0?"Rotation off":$"Rotated {rotation}°  ·  stays for the next items");}
    void Mute(){muted=!muted;mp.Set("mute",muted?"yes":"no");Redraw();}
    void Frame(bool next){if(!photo&&loaded)mp.Cmd(next?"frame-step":"frame-back-step");}
    // Saved frames are JPEGs of at most 2 MB: mpv writes quality 92 at full resolution, then if that is
    // too big the frame is re-saved at lower quality and, if needed, scaled down until it fits.
    const long MaxFrameBytes=2L*1024*1024;
    async void Snapshot(){
        if(!loaded)return;
        using var d=new SaveFileDialog{Filter="JPEG image|*.jpg",FileName=Path.GetFileNameWithoutExtension(FileNow)+"-"+(int)(time*1000)+".jpg"};
        bool resume=!paused&&!photo;mp.Set("pause","yes");
        bool ok=Ask(d)==DialogResult.OK;
        if(resume)mp.Set("pause","no");
        if(!ok)return;
        var path=d.FileName;
        try{File.Delete(path);}catch{}
        mp.Cmd("screenshot-to-file",path,"video");
        Tell("Saving frame…");
        var size=await Task.Run(()=>FitFrame(path));
        Tell(size>0?$"Saved {Path.GetFileName(path)} ({size/1048576d:0.0} MB)":"The frame could not be saved");
    }
    // mpv writes the file in the background; wait for it, then shrink it under the limit if needed.
    static long FitFrame(string path){
        long last=-1;
        for(int i=0;i<100;i++){
            Thread.Sleep(100);
            var info=new FileInfo(path);
            if(!info.Exists)continue;
            if(info.Length>0&&info.Length==last)break;
            last=info.Length;
        }
        if(!File.Exists(path))return 0;
        if(new FileInfo(path).Length<=MaxFrameBytes)return new FileInfo(path).Length;
        using var source=new Bitmap(new MemoryStream(File.ReadAllBytes(path)));
        var jpeg=System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c=>c.FormatID==System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
        byte[] Encode(Bitmap b,long quality){
            using var q=new System.Drawing.Imaging.EncoderParameters(1);
            q.Param[0]=new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality,quality);
            using var m=new MemoryStream();b.Save(m,jpeg,q);return m.ToArray();
        }
        Bitmap Scaled(int longest){
            double s=Math.Min(1,(double)longest/Math.Max(source.Width,source.Height));
            var b=new Bitmap(Math.Max(1,(int)(source.Width*s)),Math.Max(1,(int)(source.Height*s)));
            using var g=Graphics.FromImage(b);
            g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(source,0,0,b.Width,b.Height);return b;
        }
        byte[]? best=null;
        // Full resolution first, then 4K, then 1440p; within each, step the quality down.
        foreach(int longest in new[]{int.MaxValue,3840,2560,1920}){
            using var frame=longest==int.MaxValue?new Bitmap(source):Scaled(longest);
            foreach(long q in new[]{88L,82L,76L}){
                best=Encode(frame,q);
                if(best.Length<=MaxFrameBytes){File.WriteAllBytes(path,best);return best.Length;}
            }
        }
        File.WriteAllBytes(path,best!);return best!.Length;
    }
    void Zoom(double amount){
        zoom=Math.Clamp(amount,0,5);mp.Set("video-zoom",zoom);
        if(zoom==0){mp.Set("video-pan-x",0);mp.Set("video-pan-y",0);}
        Tell(zoom==0?"Fit to window":$"Zoom {Math.Pow(2,zoom):0.0}×");
    }
    int wheel;
    void Wheel(int delta){
        Wake();wheel+=delta;
        int clicks=wheel/120;wheel%=120;
        if(clicks==0||index<0||gallery||editing)return;
        if(ModifierKeys.HasFlag(Keys.Control))Zoom(zoom+clicks*.25);
        else{Step(-clicks);if(!StripOpen&&!gallery){peek=true;PlaceChrome();}} // scrolling through clips brings the strip up
    }
    protected override void OnMouseWheel(MouseEventArgs e)=>Wheel(e.Delta);
    protected override void OnMouseDown(MouseEventArgs e){
        Wake();mouse=e.Location;
        if(e.Button==MouseButtons.Right)return; // the menu opens on release, so releasing cannot pick an item
        if(e.Button!=MouseButtons.Left||index<0||gallery||editing)return;
        if(screen.Bounds.Contains(mouse)&&zoom>0){
            panning=true;origin=mouse;panX=mp.Num("video-pan-x");panY=mp.Num("video-pan-y");
        }
    }
    // Where the pointer was when the controls hid; small drifts from here don't bring them back.
    Point restingAt;
    protected override void OnMouseMove(MouseEventArgs e){
        if(mouse==e.Location)return;
        mouse=e.Location;
        if(hidden&&!panning){
            var p=Cursor.Position;
            if(Math.Abs(p.X-restingAt.X)<Px(10)&&Math.Abs(p.Y-restingAt.Y)<Px(10))return;
        }
        Wake();
        if(panning){
            mp.Set("video-pan-x",panX+(mouse.X-origin.X)/Math.Pow(2,zoom)/screen.Width);
            mp.Set("video-pan-y",panY+(mouse.Y-origin.Y)/Math.Pow(2,zoom)/screen.Height);
        }
    }
    protected override void OnMouseUp(MouseEventArgs e){panning=false;if(e.Button==MouseButtons.Right&&index>=0&&!gallery)CameraMenu();}
    protected override void OnMouseDoubleClick(MouseEventArgs e){if(screen.Visible&&screen.Bounds.Contains(e.Location))Full();}
    protected override bool ProcessCmdKey(ref Message msg,Keys key){
        // The editor page handles its own keys (CutLite's shortcuts).
        if(editing)return base.ProcessCmdKey(ref msg,key);
        Wake();
        if(key==(Keys.Control|Keys.O)){Choose();return true;}
        // The explorer works before anything has played: G opens it, Esc leaves, Backspace goes up a folder.
        if(gallery&&(key==Keys.Back||key==(Keys.Alt|Keys.Up))){GoUp();return true;}
        if(key==Keys.G&&(gallery||index<0)){Gallery();return true;}
        if(key==Keys.Escape&&gallery){Gallery();return true;}
        if(mp==null&&index<0)return base.ProcessCmdKey(ref msg,key);
        if(key==Keys.Escape){if(gallery)Gallery();else if(full)Full();else if(zoom>0)Zoom(0);return true;}
        if(index<0)return base.ProcessCmdKey(ref msg,key);
        switch(key){
            case Keys.G:Gallery();break;case Keys.T:Strip();break;case Keys.Enter:Full();break;
            case Keys.F:Star();break;case Keys.M:Mute();break;case Keys.Space:Toggle();break;
            case Keys.Left:Step(-1);break;case Keys.Right:Step(1);break;
            case Keys.Up:Volume(prefs.Volume+5);Tell($"Volume {prefs.Volume}%");break;case Keys.Down:Volume(prefs.Volume-5);Tell($"Volume {prefs.Volume}%");break;
            case Keys.J:Seek(time-5);break;case Keys.L:Seek(time+5);break;
            case Keys.OemPeriod:Frame(true);break;case Keys.Oemcomma:Frame(false);break;
            case Keys.S:Snapshot();break;case Keys.I:ToggleInfo();break;case Keys.R:Rotate();break;case Keys.Shift|Keys.R:Rotate(-90);break;
            case Keys.B:SetLook(!lut);break;case Keys.D0:Zoom(0);break;
            case Keys.A:ToggleAdjust();break;case Keys.OemOpenBrackets:Nudge(-1);break;case Keys.OemCloseBrackets:Nudge(1);break;
            case Keys.C:Captions();break;
            case Keys.E:Edit();break;
            default:return base.ProcessCmdKey(ref msg,key);
        }
        return true;
    }
}
