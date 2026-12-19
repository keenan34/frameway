using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Frameway.Edit;
using Clip=Frameway.Edit.Clip;
using Track=Frameway.Edit.Track;
using Path=System.IO.Path;

using Brush=System.Windows.Media.Brush;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using Pen=System.Windows.Media.Pen;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
using FontFamily=System.Windows.Media.FontFamily;
using Image=System.Windows.Controls.Image;
using UserControl=System.Windows.Controls.UserControl;
using Control=System.Windows.Controls.Control;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Label=System.Windows.Controls.Label;
using Orientation=System.Windows.Controls.Orientation;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using VerticalAlignment=System.Windows.VerticalAlignment;
using KeyEventArgs=System.Windows.Input.KeyEventArgs;
using MouseEventArgs=System.Windows.Input.MouseEventArgs;
using DragEventArgs=System.Windows.DragEventArgs;
using DataFormats=System.Windows.DataFormats;
using DataObject=System.Windows.DataObject;
using DragDrop=System.Windows.DragDrop;
using DragDropEffects=System.Windows.DragDropEffects;
using Cursors=System.Windows.Input.Cursors;
using TextAlignment=System.Windows.TextAlignment;
using FontStyles=System.Windows.FontStyles;
namespace Frameway.UI;

// Frameway Edit: CutLite's editor as a Frameway page. The clip you were watching opens on the timeline;
// Media lists its folder. The engine lives in Edit\ (project, playback, audio, export); this page is the
// controls around it, in Frameway's theme.
public partial class EditorView:UserControl {
    internal readonly Editor Editor=new();
    internal readonly Playback Playback;
    // Provided by the player window.
    public Func<string,ImageSource?>? Thumb;
    public Action<string>? WantThumb;
    public Func<IReadOnlyList<string>>? Luts;
    public Func<System.Windows.Forms.CommonDialog,bool>? Ask;
    public Action? Back;
    readonly Dictionary<string,MediaItem> probed=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,float[]?> peaks=[];
    readonly DispatcherTimer autosave=new(){Interval=TimeSpan.FromSeconds(1.5)};
    static readonly string Projects=Path.Combine(Media.Root,"Projects");
    string side="inspector";

    public EditorView(){
        InitializeComponent();
        Playback=new Playback(Editor);
        Screen.Attach(Editor,Playback);
        Timeline.Attach(Editor);
        Timeline.Thumb=m=>{var art=Thumb?.Invoke(m.Path);if(art==null)WantThumb?.Invoke(m.Path);return art;};
        Timeline.Peaks=m=>{
            if(peaks.TryGetValue(m.Id,out var p))return p;
            peaks[m.Id]=null;
            _=Task.Run(async()=>{var r=await MediaInfo.Peaks(m);Dispatcher.Invoke(()=>{peaks[m.Id]=r;Timeline.InvalidateVisual();});});
            return null;
        };
        Timeline.Scrubbing=()=>Playback.Pause();
        Timeline.DropMedia=(path,track,t)=>_=AddFile(path,track,t);
        Timeline.ExtentChanged+=SyncScroll;
        TimelineScroll.Scroll+=(_,e)=>Timeline.Offset=e.NewValue;

        Editor.Changed+=Changed;
        Playback.StateChanged+=Transport;
        Playback.Redraw+=Times;
        CompositionTarget.Rendering+=Frame;

        BackButton.Click+=(_,_)=>Leave();
        UndoButton.Click+=(_,_)=>Editor.Undo();
        RedoButton.Click+=(_,_)=>Editor.Redo();
        ProjectButton.Click+=(_,_)=>ProjectMenu();
        SequenceButton.Click+=(_,_)=>SequenceMenu();
        ExportButton.Click+=(_,_)=>ShowExport();
        TitleButton.Click+=(_,_)=>Editor.AddTitle(Editor.Playhead);
        ImportButton.Click+=(_,_)=>Import();
        ProjectName.LostFocus+=(_,_)=>Rename();
        ProjectName.KeyDown+=(_,e)=>{if(e.Key is Key.Enter or Key.Escape){Rename();Focus();e.Handled=true;}};

        StartButton.Click+=(_,_)=>{Playback.Pause();Editor.SetPlayhead(0);};
        EndButton.Click+=(_,_)=>{Playback.Pause();Editor.SetPlayhead(Editor.TotalDuration);};
        BackFrame.Click+=(_,_)=>Playback.Step(-1);
        NextFrame.Click+=(_,_)=>Playback.Step(1);
        Back5.Click+=(_,_)=>Editor.SetPlayhead(Math.Max(0,Editor.Playhead-5));
        Fwd5.Click+=(_,_)=>Editor.SetPlayhead(Math.Min(Editor.TotalDuration,Editor.Playhead+5));
        PlayButton.Click+=(_,_)=>Playback.Toggle();
        LoopButton.Click+=(_,_)=>{Playback.Loop=!Playback.Loop;LoopButton.IsOn=Playback.Loop;};
        Position.Moved+=(f,_)=>{Playback.Pause();Editor.SetPlayhead(f*Editor.TotalDuration);};

        SelectTool.Click+=(_,_)=>Editor.SetTool("select");
        RazorTool.Click+=(_,_)=>Editor.SetTool("razor");
        SnapTool.Click+=(_,_)=>{Editor.Snap=SnapTool.IsChecked==true;Editor.Emit("ui");};
        SplitButton.Click+=(_,_)=>Editor.SplitAtPlayhead();
        UnlinkButton.Click+=(_,_)=>Editor.Unlink();
        DeleteButton.Click+=(_,_)=>Editor.DeleteSelected();
        RippleButton.Click+=(_,_)=>Editor.DeleteSelected(true);
        Zoom.Moved+=(f,_)=>Editor.SetZoom(15*Math.Pow(16,f)); // 15 to 240 px a second, evenly on a log scale

        InspectorTab.Checked+=(_,_)=>{side="inspector";Panel();};
        ColorTab.Checked+=(_,_)=>{side="color";Panel();};
        MixerTab.Checked+=(_,_)=>{side="mixer";Panel();};

        autosave.Tick+=(_,_)=>{autosave.Stop();SaveProject();};
        Pool.SizeChanged+=(_,_)=>PoolResized();
        PreviewKeyDown+=Keys;
        Loaded+=(_,_)=>{TimelineView.Accent=(Brush)FindResource("Accent");Refresh();};
    }

    // ── Opening ──
    // Starts a new sequence with this file on it (or empty), the sequence matching the clip, the
    // playhead where the player was, and Media listing the folder's files.
    // rotation: the turn set in the player, given to the clip so it opens the way you were watching it.
    public async Task Start(string? file,double at,IEnumerable<string> folder,int rotation=0){
        Playback.Pause();
        SaveProject();
        if(file!=null)file=Path.GetFullPath(file);
        var pool=folder.Select(Path.GetFullPath).Where(MediaInfo.Usable).Distinct(StringComparer.OrdinalIgnoreCase).Take(400).ToList();
        if(file!=null&&!pool.Contains(file,StringComparer.OrdinalIgnoreCase))pool.Insert(0,file);
        poolFiles.Clear();poolFiles.AddRange(pool);
        BuildPool();
        var name=file!=null?Path.GetFileNameWithoutExtension(file):"Untitled Sequence";
        // Editing the same clip again picks up its project where you left it.
        if(file!=null&&Resume(name,file)){Refresh();Focus();return;}
        Editor.Reset();
        Editor.Project.Name=Unique(name);
        if(file!=null&&await Probe(file) is {} media){
            if(media.HasVideo&&media.Width>0)Editor.SetResolution(media.Width,media.Height,media.Fps);
            var made=Editor.AddToTimeline(media,"V1",0);
            foreach(var c in made)if(c.Visual)c.Rotation=rotation;
            Editor.Select([]);
            Editor.SetPlayhead(Math.Clamp(at,0,media.Duration));
        }
        Refresh();
        Focus();
    }
    bool Resume(string name,string file){
        var saved=FileOf(name);
        try{
            if(!File.Exists(saved)||Editor.Parse(File.ReadAllText(saved)) is not {} p)return false;
            if(!p.Media.Any(m=>m.Path.Equals(file,StringComparison.OrdinalIgnoreCase)))return false;
            Editor.Load(p);
            foreach(var m in p.Media)probed[m.Path]=m;
            Note("Opened your earlier edit of "+Path.GetFileName(file));
            return true;
        }catch{return false;}
    }
    async Task<MediaItem?> Probe(string path){
        if(probed.TryGetValue(path,out var m))return m;
        m=await Task.Run(()=>MediaInfo.Probe(path));
        if(m!=null)probed[path]=m;
        return m;
    }
    // Adds a file where it was dropped; several dropped together follow each other.
    double nextDrop=-1;string nextTrack="";
    async Task AddFile(string path,string? track,double at){
        if(!MediaInfo.Usable(path))return;
        if(track==nextTrack&&nextDrop>at)at=nextDrop;
        var media=await Probe(path);
        if(media==null){Note("Can't open "+Path.GetFileName(path));return;}
        var made=Editor.AddToTimeline(media,track,at);
        nextTrack=track??"";nextDrop=made.Count>0?made.Max(c=>c.End):at;
        if(Editor.Project.Clips.Count==made.Count&&media.HasVideo&&media.Width>0)Editor.SetResolution(media.Width,media.Height,media.Fps);
    }
    void Import(){
        using var d=new System.Windows.Forms.OpenFileDialog{Multiselect=true,
            Filter="Video, photos and sound|"+string.Join(";",(Media.Photos+" .mov .mp4 .mkv .avi .webm .m4v .mts .m2ts .wmv .mxf .mpg .mpeg "+string.Join(' ',MediaInfo.AudioTypes)).Split(' ').Select(x=>"*"+x))+"|All files|*.*"};
        if(Ask?.Invoke(d)!=true)return;
        foreach(var f in d.FileNames)if(!poolFiles.Contains(f,StringComparer.OrdinalIgnoreCase))poolFiles.Add(f);
        BuildPool();
    }
    // Media pool: Videos, Photos and Sound, each a grid of equal tiles (two columns at least, more as
    // the panel widens; drag its edge to resize). A tile is a 16:9 picture, a badge on videos, the name.
    readonly List<string> poolFiles=[];
    readonly List<UniformGrid> poolGrids=[];
    const double TileMin=124;
    void BuildPool(){
        Pool.Children.Clear();poolGrids.Clear();thumbTargets.Clear();
        var groups=new[]{
            ("Videos",poolFiles.Where(f=>!Media.Photo(f)&&!MediaInfo.Audio(f))),
            ("Photos",poolFiles.Where(Media.Photo)),
            ("Sound",poolFiles.Where(MediaInfo.Audio))};
        foreach(var (title,files) in groups){
            var list=files.OrderBy(f=>Path.GetFileName(f),StringComparer.OrdinalIgnoreCase).ToList();
            if(list.Count==0)continue;
            var head=new DockPanel{Margin=new Thickness(2,Pool.Children.Count==0?2:14,2,8)};
            var count=Label(list.Count.ToString(),11,"TextTertiary");DockPanel.SetDock(count,Dock.Right);
            head.Children.Add(count);head.Children.Add(Label(title.ToUpperInvariant(),11,"TextTertiary",true));
            Pool.Children.Add(head);
            var grid=new UniformGrid{Columns=PoolColumns()};
            foreach(var f in list)grid.Children.Add(Tile(f));
            poolGrids.Add(grid);Pool.Children.Add(grid);
        }
        if(poolFiles.Count==0){var e=Label("Import files with + above, or drag them in from File Explorer.",12,"TextTertiary");e.Margin=new Thickness(2,8,2,0);Pool.Children.Add(e);}
    }
    int PoolColumns()=>Math.Max(2,(int)((Pool.ActualWidth>0?Pool.ActualWidth:240)/TileMin));
    void PoolResized(){
        int c=PoolColumns();
        foreach(var g in poolGrids)if(g.Columns!=c)g.Columns=c;
    }
    FrameworkElement Tile(string path){
        bool sound=MediaInfo.Audio(path),photo=Media.Photo(path);
        var picture=new Border{CornerRadius=new CornerRadius(6),Background=new SolidColorBrush(Color.FromRgb(0x33,0x33,0x33)),ClipToBounds=true};
        var glyph=new TextBlock{Text=sound?"\uE8D6":photo?"\uE91B":"\uE714",FontSize=18,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        glyph.SetResourceReference(TextBlock.FontFamilyProperty,"FontIcons");glyph.SetResourceReference(TextBlock.ForegroundProperty,"TextTertiary");
        var layers=new Grid();layers.Children.Add(glyph);
        if(!sound&&!photo){
            var badge=new Border{HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(5),Width=20,Height=14,CornerRadius=new CornerRadius(3)};
            badge.SetResourceReference(Border.BackgroundProperty,"Badge");
            var play=new TextBlock{Text="\uE768",FontSize=8,Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            play.SetResourceReference(TextBlock.FontFamilyProperty,"FontIcons");
            badge.Child=play;layers.Children.Add(badge);
        }
        picture.Child=layers;
        void Show(ImageSource art){picture.Background=new ImageBrush(art){Stretch=Stretch.UniformToFill};glyph.Visibility=Visibility.Collapsed;}
        if(!sound){if(Thumb?.Invoke(path) is {} art)Show(art);else WantThumb?.Invoke(path);}
        var ring=new Border{CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(2),BorderBrush=Brushes.Transparent,Margin=new Thickness(-3)};
        var frame=new Grid();frame.Children.Add(ring);frame.Children.Add(picture);
        var name=Label(Path.GetFileName(path),11.5,"TextSecondary");
        name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;name.Margin=new Thickness(1,5,1,0);
        var tile=new StackPanel{Margin=new Thickness(4,0,4,12),Tag=path,Background=Brushes.Transparent,Cursor=Cursors.Hand};
        tile.Children.Add(frame);tile.Children.Add(name);
        // Keep the picture 16:9 at any tile width.
        tile.SizeChanged+=(_,e)=>picture.Height=Math.Max(30,e.NewSize.Width*9/16);
        tile.MouseEnter+=(_,_)=>{ring.BorderBrush=new SolidColorBrush(Color.FromArgb(0x40,255,255,255));name.SetResourceReference(TextBlock.ForegroundProperty,"TextPrimary");};
        tile.MouseLeave+=(_,_)=>{ring.BorderBrush=Brushes.Transparent;name.SetResourceReference(TextBlock.ForegroundProperty,"TextSecondary");};
        Hint.SetText(tile,Path.GetFileName(path)+"\nDrag to the timeline, or double-click to add it at the playhead");
        Point? down=null;
        tile.MouseLeftButtonDown+=(_,e)=>{
            if(e.ClickCount==2){_=AddFile(path,sound?"A1":"V1",Editor.Playhead);e.Handled=true;return;}
            down=e.GetPosition(tile);
        };
        tile.MouseMove+=(_,e)=>{
            if(down is not {} d||e.LeftButton!=MouseButtonState.Pressed)return;
            var p=e.GetPosition(tile);
            if(Math.Abs(p.X-d.X)+Math.Abs(p.Y-d.Y)<6)return;
            down=null;
            DragDrop.DoDragDrop(tile,new DataObject("FramewayMedia",path),DragDropEffects.Copy);
        };
        tile.MouseLeftButtonUp+=(_,_)=>down=null;
        thumbTargets[path]=Show;
        return tile;
    }
    readonly Dictionary<string,Action<ImageSource>> thumbTargets=new(StringComparer.OrdinalIgnoreCase);
    // The player's thumbnail queue delivered a picture.
    public void Thumbnail(string path,ImageSource? art){
        if(art==null)return;
        if(thumbTargets.TryGetValue(path,out var show))show(art);
        Timeline.InvalidateVisual();
    }

    // ── Keeping the page in step ──
    void Changed(string what){
        switch(what){
            case "project":Refresh();Dirty();break;
            // Not while a fader is being dragged: rebuilding would swap it out from under the mouse.
            case "tracks":Headers_();Dirty();if(side=="mixer"&&!dragging)Panel();break;
            case "selection":Panel();break;
            case "history":UndoButton.IsEnabled=Editor.CanUndo;RedoButton.IsEnabled=Editor.CanRedo;break;
            case "ui":SelectTool.IsChecked=Editor.Tool=="select";RazorTool.IsChecked=Editor.Tool=="razor";SnapTool.IsChecked=Editor.Snap;
                Zoom.Value=Math.Log(Editor.PxPerSec/15)/Math.Log(16);SyncScroll();break;
            case "playhead":Times();break;
        }
    }
    void Refresh(){
        var p=Editor.Project;
        if(!ProjectName.IsKeyboardFocused)ProjectName.Text=p.Name;
        SequenceText.Text=$"{p.Width} × {p.Height}  ·  {Fps(p.Fps)} fps";
        EmptyHint.Visibility=p.Clips.Count==0?Visibility.Visible:Visibility.Collapsed;
        UndoButton.IsEnabled=Editor.CanUndo;RedoButton.IsEnabled=Editor.CanRedo;
        Zoom.Value=Math.Log(Editor.PxPerSec/15)/Math.Log(16);
        Headers_();Times();Transport();SyncScroll();
        if(!dragging)Panel();
        Screen.InvalidateVisual();Timeline.InvalidateVisual();
    }
    static string Fps(double f)=>Math.Abs(f-Math.Round(f))<0.001?Math.Round(f).ToString():f.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture);
    void Times(){
        double fps=Editor.Project.Fps>0?Editor.Project.Fps:30,total=Editor.TotalDuration;
        Now.Text=Editor.Timecode(Editor.Playhead,fps);
        Length.Text=Editor.Timecode(total,fps);
        Position.Value=total>0?Math.Clamp(Editor.Playhead/total,0,1):0;
    }
    void Transport(){
        PlayButton.Content=Playback.Playing?"\uE769":"\uE768";
        Hint.SetText(PlayButton,Playback.Playing?"Pause  (Space)":"Play  (Space)");
        ShuttleText.Text=Playback.Playing&&Playback.Shuttle!=1?$"{Playback.Shuttle:0}×":"";
    }
    void SyncScroll(){
        double extent=Timeline.Extent,view=Timeline.ActualWidth;
        TimelineScroll.Maximum=Math.Max(0,extent-view);
        TimelineScroll.ViewportSize=view;
        TimelineScroll.Value=Timeline.Offset;
        TimelineScroll.Visibility=extent>view+1?Visibility.Visible:Visibility.Hidden;
    }
    long nextMeters;
    void Frame(object? s,EventArgs e){
        if(!IsVisible)return;
        Playback.Tick();
        if(Environment.TickCount64>=nextMeters){nextMeters=Environment.TickCount64+50;Meters();}
    }
    // Track headers: the name and its switches (visibility or mute/solo, and lock), one row per lane.
    void Headers_(){
        Headers.Children.Clear();
        foreach(var t in Editor.Project.Tracks){
            var row=new Grid{Height=TimelineView.Lane+TimelineView.Gap,Margin=new Thickness(10,0,6,0)};
            var name=new TextBlock{Text=t.Name,FontSize=12,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
            name.SetResourceReference(TextBlock.ForegroundProperty,"TextSecondary");name.SetResourceReference(TextBlock.FontFamilyProperty,"FontText");
            row.Children.Add(name);
            var switches=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
            if(t.Video)switches.Children.Add(Switch(t.Visible?"\uE7B3":"\uED1A",!t.Visible,t.Visible?"Hide this track":"Show this track",()=>Editor.UpdateTrack(t.Id,x=>x.Visible=!x.Visible)));
            else{
                switches.Children.Add(Switch("M",t.Muted,"Mute",()=>Editor.UpdateTrack(t.Id,x=>x.Muted=!x.Muted),text:true));
                switches.Children.Add(Switch("S",t.Solo,"Solo",()=>Editor.UpdateTrack(t.Id,x=>x.Solo=!x.Solo),text:true));
            }
            switches.Children.Add(Switch(t.Locked?"\uE72E":"\uE785",t.Locked,t.Locked?"Unlock":"Lock",()=>Editor.UpdateTrack(t.Id,x=>x.Locked=!x.Locked)));
            row.Children.Add(switches);
            Headers.Children.Add(row);
        }
    }
    static IconButton Switch(string glyph,bool on,string hint,Action act,bool text=false){
        var b=new IconButton{Content=glyph,Width=24,Height=24,FontSize=text?11:12,IsOn=on,Focusable=false};
        if(text)b.SetResourceReference(Control.FontFamilyProperty,"FontText");
        Hint.SetText(b,hint);
        b.Click+=(_,_)=>act();
        return b;
    }

    // ── Keyboard (CutLite's shortcuts) ──
    void Keys(object s,KeyEventArgs e){
        if(ExportLayer.Visibility==Visibility.Visible){if(e.Key==Key.Escape&&!exporting){HideExport();e.Handled=true;}return;}
        if(Keyboard.FocusedElement is TextBox){if(e.Key==Key.Escape)Focus();return;}
        bool ctrl=(Keyboard.Modifiers&ModifierKeys.Control)!=0,shift=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
        e.Handled=true;
        // With Alt held, WPF reports the key as Key.System and the real one in SystemKey.
        switch(e.Key==Key.System?e.SystemKey:e.Key){
            case Key.Space:Playback.Toggle();break;
            case Key.K when ctrl:Editor.SplitAtPlayhead();break;
            case Key.K:Playback.Pause();break;
            case Key.L when ctrl:Editor.Unlink();break;
            case Key.L:Playback.ShuttleForward();break;
            case Key.J:Editor.SetPlayhead(Math.Max(0,Editor.Playhead-5));break;
            case Key.OemComma:Playback.Step(-1);break;
            case Key.OemPeriod:Playback.Step(1);break;
            case Key.Home:Playback.Pause();Editor.SetPlayhead(0);break;
            case Key.End:Playback.Pause();Editor.SetPlayhead(Editor.TotalDuration);break;
            case Key.V:Editor.SetTool("select");break;
            case Key.I:Editor.Project.MarkIn=Editor.Playhead;if(Editor.Project.MarkOut<=Editor.Playhead)Editor.Project.MarkOut=null;Note("In point set  (export a range from Export)");Timeline.InvalidateVisual();Dirty();break;
            case Key.O:Editor.Project.MarkOut=Editor.Playhead;if(Editor.Project.MarkIn>=Editor.Playhead)Editor.Project.MarkIn=null;Note("Out point set  (export a range from Export)");Timeline.InvalidateVisual();Dirty();break;
            case Key.X when (Keyboard.Modifiers&ModifierKeys.Alt)!=0:Editor.Project.MarkIn=Editor.Project.MarkOut=null;Note("In and Out cleared");Timeline.InvalidateVisual();Dirty();break;
            case Key.C:Editor.SetTool("razor");break;
            case Key.S when ctrl:SaveProject();Note("Saved");break;
            case Key.S:Editor.Snap=!Editor.Snap;Editor.Emit("ui");break;
            case Key.Delete or Key.Back:Editor.DeleteSelected(shift);break;
            case Key.Z when ctrl:if(shift)Editor.Redo();else Editor.Undo();break;
            case Key.Y when ctrl:Editor.Redo();break;
            case Key.OemPlus or Key.Add:Editor.SetZoom(Editor.PxPerSec*1.25);break;
            case Key.OemMinus or Key.Subtract:Editor.SetZoom(Editor.PxPerSec*0.8);break;
            case Key.Left:Playback.Step(-1);break;
            case Key.Right:Playback.Step(1);break;
            case Key.Escape:Leave();break;
            default:e.Handled=false;break;
        }
    }
    public void Leave(){Playback.Pause();SaveProject();Back?.Invoke();}
    // Frameway is closing: save, and stop the sound and every decoder.
    public void Shutdown(){Playback.Pause();SaveProject();Playback.Dispose();CompositionTarget.Rendering-=Frame;}

    // ── Projects: autosaved under %LOCALAPPDATA%\Frameway\Projects ──
    void Dirty(){autosave.Stop();autosave.Start();}
    string FileOf(string name)=>Path.Combine(Projects,string.Concat(name.Split(Path.GetInvalidFileNameChars()))+".json");
    void SaveProject(){
        if(Editor.Project.Clips.Count==0)return;
        try{Directory.CreateDirectory(Projects);File.WriteAllText(FileOf(Editor.Project.Name),Editor.Save());Saved.Text="Saved";}
        catch(Exception ex){Saved.Text="Not saved: "+ex.Message;}
    }
    string Unique(string name){
        if(!File.Exists(FileOf(name)))return name;
        for(int i=2;;i++)if(!File.Exists(FileOf($"{name} {i}")))return $"{name} {i}";
    }
    void Rename(){
        var name=ProjectName.Text.Trim();
        if(name==""||name==Editor.Project.Name){ProjectName.Text=Editor.Project.Name;return;}
        var old=FileOf(Editor.Project.Name);
        Editor.Project.Name=name;
        try{if(File.Exists(old))File.Delete(old);}catch{}
        SaveProject();
    }
    void ProjectMenu(){
        var m=new Flyout().Header("Project");
        m.Item("New project",()=>{SaveProject();Editor.Reset();Editor.Project.Name=Unique("Untitled Sequence");Refresh();});
        m.Item("Save",()=>{SaveProject();Note("Saved");},keys:"Ctrl+S");
        var saved=Directory.Exists(Projects)?new DirectoryInfo(Projects).GetFiles("*.json").OrderByDescending(f=>f.LastWriteTime).Take(12).ToList():[];
        if(saved.Count>0){
            m.Separator().Header("Open");
            foreach(var f in saved)m.Item(Path.GetFileNameWithoutExtension(f.Name),()=>Open(f.FullName),Path.GetFileNameWithoutExtension(f.Name)==Editor.Project.Name);
        }
        m.Separator();
        m.Item("All projects…",ShowProjects);
        m.Open(ProjectButton,()=>{});
    }
    // Every saved project, newest first: open one, or delete it (click Delete, then Confirm).
    void ShowProjects(){
        Playback.Pause();
        ExportCard.Children.Clear();
        var title=Label("Projects",20,"TextPrimary",true);title.SetResourceReference(TextBlock.FontFamilyProperty,"FontDisplay");
        ExportCard.Children.Add(title);
        var files=Directory.Exists(Projects)?new DirectoryInfo(Projects).GetFiles("*.json").OrderByDescending(f=>f.LastWriteTime).ToList():[];
        var sub=Label(files.Count==0?"No saved projects yet. Projects save themselves as you edit.":files.Count==1?"1 project":$"{files.Count} projects",12,"TextTertiary");
        sub.Margin=new Thickness(0,2,0,12);ExportCard.Children.Add(sub);
        var list=new StackPanel();
        foreach(var f in files){
            var name=Path.GetFileNameWithoutExtension(f.Name);
            int clips=0;try{clips=Editor.Parse(File.ReadAllText(f.FullName))?.Clips.Count??0;}catch{}
            var row=new Grid{Margin=new Thickness(0,0,0,6),Background=Brushes.Transparent};
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var n=Label(name+(name==Editor.Project.Name?"  (open)":""),13,"TextPrimary");n.TextWrapping=TextWrapping.NoWrap;n.TextTrimming=TextTrimming.CharacterEllipsis;
            text.Children.Add(n);
            text.Children.Add(Label($"{f.LastWriteTime:MMM d, h:mm tt}  ·  {clips} clip{(clips==1?"":"s")}",11,"TextTertiary"));
            row.Children.Add(text);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            var open=new Button{Content="Open",Height=28,Padding=new Thickness(12,0,12,0),Margin=new Thickness(8,0,6,0)};open.SetResourceReference(StyleProperty,"Standard");
            var delete=new Button{Content="Delete",Height=28,Padding=new Thickness(12,0,12,0)};delete.SetResourceReference(StyleProperty,"Standard");
            open.Click+=(_,_)=>{HideExport();if(name!=Editor.Project.Name)Open(f.FullName);};
            bool armed=false;
            delete.Click+=(_,_)=>{
                if(!armed){armed=true;delete.Content="Confirm";delete.SetResourceReference(StyleProperty,"AccentButton");return;}
                try{File.Delete(f.FullName);}catch(Exception ex){Note("Can't delete: "+ex.Message);return;}
                // Deleting the open project leaves an empty one, so autosave doesn't bring it back.
                if(name==Editor.Project.Name){Editor.Reset();Editor.Project.Name=Unique("Untitled Sequence");Refresh();}
                Note("Deleted "+name);
                ShowProjects();
            };
            delete.MouseLeave+=(_,_)=>{if(armed){armed=false;delete.Content="Delete";delete.SetResourceReference(StyleProperty,"Standard");}};
            buttons.Children.Add(open);buttons.Children.Add(delete);
            Grid.SetColumn(buttons,1);row.Children.Add(buttons);
            list.Children.Add(row);
        }
        ExportCard.Children.Add(new ScrollViewer{Content=list,MaxHeight=420,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Focusable=false});
        var close=new Button{Content="Close",Height=32,MinWidth=96,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
        close.SetResourceReference(StyleProperty,"Standard");close.Click+=(_,_)=>HideExport();
        ExportCard.Children.Add(close);
        ExportLayer.Visibility=Visibility.Visible;
    }
    void Open(string file){
        try{
            SaveProject();
            if(Editor.Parse(File.ReadAllText(file)) is not {} p)return;
            Editor.Load(p);
            foreach(var m in p.Media)probed[m.Path]=m;
            var missing=p.Media.Count(m=>!File.Exists(m.Path));
            if(missing>0)Note(missing==1?"1 file in this project is missing":$"{missing} files in this project are missing");
        }catch(Exception ex){Note("Can't open the project: "+ex.Message);}
    }
    void SequenceMenu(){
        var p=Editor.Project;
        var m=new Flyout().Header("Size");
        foreach(var (w,h,label) in new[]{(3840,2160,"4K UHD  3840 × 2160"),(4096,2160,"DCI 4K  4096 × 2160"),(1920,1080,"HD  1920 × 1080"),(1080,1920,"Vertical  1080 × 1920"),(1080,1080,"Square  1080 × 1080")})
            m.Choice("size",label,()=>Editor.SetResolution(w,h,p.Fps),p.Width==w&&p.Height==h);
        m.Separator().Header("Frame rate");
        foreach(var f in new[]{23.976,24,25,29.97,30,50,59.94,60})
            m.Choice("fps",Fps(f)+" fps",()=>Editor.SetResolution(p.Width,p.Height,f),Math.Abs(p.Fps-f)<0.01);
        m.Open(SequenceButton,()=>{});
    }
    // A short status message in the top bar.
    readonly DispatcherTimer noteTimer=new(){Interval=TimeSpan.FromSeconds(2.5)};
    internal void Note(string text){
        Saved.Text=text;
        noteTimer.Stop();noteTimer.Tick-=ClearNote;noteTimer.Tick+=ClearNote;noteTimer.Start();
    }
    void ClearNote(object? s,EventArgs e){noteTimer.Stop();Saved.Text="";}
}
