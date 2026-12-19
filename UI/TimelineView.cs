using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Frameway.Edit;
using Clip=Frameway.Edit.Clip;
using Track=Frameway.Edit.Track;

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

// The editor's timeline (CutLite's public/js/timeline.js), drawn in one pass: ruler, one lane per track,
// clips with a thumbnail or waveform, fades, the snap guide, the razor guide and the playhead.
// Select clips (Shift adds, Alt leaves the linked partner out), drag to move (a single clip or a linked
// pair can change tracks), drag an edge to trim, click with the razor to cut, click the ruler or an
// empty lane to move the playhead. Snapping pulls to clip edges, the playhead and zero within 9 px.
sealed class TimelineView:FrameworkElement {
    public const double Ruler=28,Lane=54,Gap=2;
    Editor? editor;
    public Func<MediaItem,ImageSource?>? Thumb;
    public Func<MediaItem,float[]?>? Peaks;
    public Action? Scrubbing;                                 // the user grabbed the ruler (pause playback)
    public Action<string,string,double>? DropMedia;           // path, track id, time
    public event Action? ExtentChanged;
    double offset;                                            // horizontal scroll in pixels
    double? snapAt,razorAt;
    public static Brush Accent=Brushes.SteelBlue;

    // Clip colors: steel for pictures, dusk violet for sound, amber for titles. No green, per Frameway's look.
    static readonly Brush VideoFill=Freeze(new SolidColorBrush(Color.FromRgb(0x33,0x44,0x58)));
    static readonly Brush ImageFill=Freeze(new SolidColorBrush(Color.FromRgb(0x3A,0x46,0x55)));
    static readonly Brush AudioFill=Freeze(new SolidColorBrush(Color.FromRgb(0x3A,0x33,0x52)));
    static readonly Brush TitleFill=Freeze(new SolidColorBrush(Color.FromRgb(0x5A,0x45,0x2C)));
    static readonly Brush Wave=Freeze(new SolidColorBrush(Color.FromArgb(0xC8,0xB9,0xA9,0xEE)));
    static readonly Brush LaneFill=Freeze(new SolidColorBrush(Color.FromArgb(0x0A,255,255,255)));
    static readonly Brush RulerFill=Freeze(new SolidColorBrush(Color.FromRgb(0x24,0x24,0x24)));
    static readonly Pen Major=Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x69,0x69,0x69)),1));
    static readonly Pen Minor=Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x3A,0x3A,0x3A)),1));
    static readonly Pen Edge=Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x30,255,255,255)),1));
    static readonly Pen Head=Freeze(new Pen(Brushes.White,1.5));
    static readonly Pen Snap=Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xFF,0xD5,0x66)),1){DashStyle=DashStyles.Dash});
    static readonly Pen Razor=Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x6B)),1));
    static readonly Brush OutsideRange=Freeze(new SolidColorBrush(Color.FromArgb(0x3C,0,0,0)));
    static readonly Brush Shade=Freeze(new SolidColorBrush(Color.FromArgb(0x55,0,0,0)));
    static T Freeze<T>(T f) where T:Freezable{f.Freeze();return f;}

    // The playhead is its own small layer that only slides (a transform), so playback doesn't redraw every
    // clip, thumbnail and waveform 60 times a second; the timeline itself redraws only when it changes.
    readonly DrawingVisual head=new();
    readonly TranslateTransform headAt=new();
    double headHeight=-1;
    protected override int VisualChildrenCount=>1;
    protected override Visual GetVisualChild(int index)=>head;
    public TimelineView(){
        ClipToBounds=true;Focusable=true;AllowDrop=true;
        Cursor=Cursors.Arrow;
        head.Transform=headAt;
        AddVisualChild(head);
    }
    void MoveHead(){
        if(editor==null)return;
        double bottom=LaneTop(editor.Project.Tracks.Count);
        if(bottom!=headHeight){
            headHeight=bottom;
            using var dc=head.RenderOpen();
            dc.DrawLine(Head,new Point(0.5,6),new Point(0.5,bottom));
            var cap=new StreamGeometry();
            using(var g=cap.Open()){g.BeginFigure(new Point(-5.5,0),true,true);g.LineTo(new Point(6.5,0),true,false);g.LineTo(new Point(6.5,6),true,false);g.LineTo(new Point(0.5,11),true,false);g.LineTo(new Point(-5.5,6),true,false);}
            cap.Freeze();
            dc.DrawGeometry(Brushes.White,null,cap);
        }
        headAt.X=Math.Round(X(editor.Playhead));
    }
    public void Attach(Editor e){
        editor=e;
        e.Changed+=what=>{
            if(what=="playhead"){
                if(e.Playhead*e.PxPerSec is var x&&(x<offset||x>offset+ActualWidth-40)&&!dragging)
                    Offset=Math.Max(0,x-ActualWidth*0.25); // keep the playhead in view while playing
                MoveHead();
                return;
            }
            InvalidateVisual();
            if(what is "project" or "ui")ExtentChanged?.Invoke();
        };
    }
    public double Offset{get=>offset;set{offset=Math.Clamp(value,0,Math.Max(0,Extent-ActualWidth));InvalidateVisual();ExtentChanged?.Invoke();}}
    public double Extent=>editor==null?0:Math.Max(ActualWidth,Math.Ceiling(Math.Max(30,editor.TotalDuration+15)*editor.PxPerSec));
    double X(double t)=>t*(editor?.PxPerSec??70)-offset;
    double T(double x)=>Math.Max(0,(x+offset)/(editor?.PxPerSec??70));
    public static double LaneTop(int i)=>Ruler+i*(Lane+Gap);
    int LaneAt(double y){int i=(int)Math.Floor((y-Ruler)/(Lane+Gap));return y<Ruler||editor==null||i>=editor.Project.Tracks.Count?-1:i;}
    Rect ClipRect(Clip c,int lane)=>new(X(c.Start),LaneTop(lane)+1,Math.Max(2,c.Duration*editor!.PxPerSec),Lane-2);

    protected override void OnRender(DrawingContext dc){
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        if(editor==null)return;
        var p=editor.Project;
        double pps=editor.PxPerSec;
        // Ruler: a label every 1, 2, 5 or 10 s depending on zoom, five ticks between.
        dc.DrawRectangle(RulerFill,null,new Rect(0,0,ActualWidth,Ruler));
        // In/Out range: a band on the ruler, and the lanes outside it dimmed.
        if(p.MarkIn is {} mi||p.MarkOut is not null){
            double a=X(p.MarkIn??0),b=X(p.MarkOut??Math.Max(editor.TotalDuration,p.MarkIn??0));
            var band=new SolidColorBrush(((SolidColorBrush)Accent).Color){Opacity=0.45};
            dc.DrawRectangle(band,null,new Rect(Math.Max(0,a),Ruler-6,Math.Max(0,Math.Min(ActualWidth,b)-Math.Max(0,a)),6));
            double lanes=LaneTop(p.Tracks.Count);
            if(a>0)dc.DrawRectangle(OutsideRange,null,new Rect(0,Ruler,Math.Min(a,ActualWidth),lanes-Ruler));
            if(b<ActualWidth)dc.DrawRectangle(OutsideRange,null,new Rect(Math.Max(0,b),Ruler,ActualWidth-Math.Max(0,b),lanes-Ruler));
        }
        double major=pps<25?10:pps<55?5:pps<110?2:1,minor=major/5;
        for(double s=Math.Floor(T(0)/minor)*minor;X(s)<=ActualWidth;s+=minor){
            double x=Math.Round(X(s))+0.5;
            bool isMajor=Math.Abs(s/major-Math.Round(s/major))<0.001;
            dc.DrawLine(isMajor?Major:Minor,new Point(x,isMajor?10:18),new Point(x,Ruler));
            if(isMajor)dc.DrawText(Text($"{(int)(s/60):00}:{(int)Math.Round(s%60):00}",10,Brushes.Gray),new Point(x+4,3));
        }
        for(int i=0;i<p.Tracks.Count;i++){
            var tr=p.Tracks[i];
            dc.DrawRectangle(LaneFill,null,new Rect(0,LaneTop(i),ActualWidth,Lane));
            foreach(var c in p.Clips.Where(c=>c.TrackId==tr.Id)){
                var r=ClipRect(c,i);
                if(r.Right<0||r.Left>ActualWidth)continue;
                DrawClip(dc,c,r,tr);
            }
            if(tr.Locked)dc.DrawRectangle(Shade,null,new Rect(0,LaneTop(i),ActualWidth,Lane));
        }
        double bottom=LaneTop(p.Tracks.Count);
        if(snapAt is {} sa)dc.DrawLine(Snap,new Point(X(sa),Ruler),new Point(X(sa),bottom));
        if(razorAt is {} ra&&editor.Tool=="razor")dc.DrawLine(Razor,new Point(ra,Ruler),new Point(ra,bottom));
        MoveHead();
    }
    void DrawClip(DrawingContext dc,Clip c,Rect r,Track tr){
        bool selected=editor!.Selected.Contains(c.Id);
        var fill=c.Type switch{"audio"=>AudioFill,"title"=>TitleFill,"image"=>ImageFill,_=>VideoFill};
        var geometry=new RectangleGeometry(r,4,4);
        dc.PushClip(geometry);
        dc.DrawRectangle(fill,null,r);
        var media=editor.Media(c.MediaId);
        if(c.Type is "video" or "image"&&media!=null&&Thumb?.Invoke(media) is {} art){
            double h=r.Height-18,w=Math.Min(r.Width,h*16/9);
            dc.PushOpacity(0.92);
            dc.DrawImage(art,new Rect(r.X,r.Y+18,w,h));
            dc.Pop();
        }
        if(c.Type=="audio"&&media!=null&&Peaks?.Invoke(media) is {Length:>0} peaks)DrawWave(dc,c,r,peaks);
        // Fades: a shaded wedge at each end.
        double pps=editor.PxPerSec;
        if(c.FadeIn>0.01)Wedge(dc,r.X,r.Y,Math.Min(r.Width,c.FadeIn*pps),r.Height,true);
        if(c.FadeOut>0.01)Wedge(dc,r.Right,r.Y,Math.Min(r.Width,c.FadeOut*pps),r.Height,false);
        var label=c.Type=="title"?(c.Text?.Content??"Title"):c.Name;
        if(c.Speed!=1&&c.Speed!=0)label+=$"  {c.Speed.ToString("0.##",CultureInfo.InvariantCulture)}×";
        if(c.Muted)label+="  (muted)";
        var text=Text(label,11,Brushes.White);
        text.MaxTextWidth=Math.Max(1,r.Width-10);text.MaxLineCount=1;text.Trimming=TextTrimming.CharacterEllipsis;
        dc.DrawText(text,new Point(r.X+6,r.Y+3));
        dc.Pop();
        dc.DrawRoundedRectangle(null,selected?new Pen(Accent,2):Edge,new Rect(r.X+0.5,r.Y+0.5,Math.Max(1,r.Width-1),r.Height-1),4,4);
        if(c.LinkId!=null&&r.Width>40)dc.DrawText(Text("\uE71B",9,Brushes.LightGray,"Segoe Fluent Icons, Segoe MDL2 Assets"),new Point(r.Right-14,r.Y+5));
    }
    void DrawWave(DrawingContext dc,Clip c,Rect r,float[] peaks){
        double pps=editor!.PxPerSec,speed=c.Speed==0?1:c.Speed,mid=r.Y+18+(r.Height-18)/2,half=(r.Height-22)/2;
        var g=new StreamGeometry();
        using(var ctx=g.Open()){
            double from=Math.Max(r.X,0),to=Math.Min(r.Right,ActualWidth);
            for(double x=from;x<to;x+=2){
                double source=c.SourceIn+(x-r.X)/pps*speed;
                int i=(int)(source*MediaInfo.PeaksPerSec);
                if(i<0||i>=peaks.Length)continue;
                double h=Math.Max(0.5,peaks[i]*half);
                ctx.BeginFigure(new Point(x,mid-h),false,false);ctx.LineTo(new Point(x,mid+h),true,false);
            }
        }
        g.Freeze();
        dc.DrawGeometry(null,new Pen(Wave,1.2),g);
    }
    static void Wedge(DrawingContext dc,double x,double y,double w,double h,bool start){
        var g=new StreamGeometry();
        using(var c=g.Open()){
            if(start){c.BeginFigure(new Point(x,y),true,true);c.LineTo(new Point(x+w,y),true,false);c.LineTo(new Point(x,y+h),true,false);}
            else{c.BeginFigure(new Point(x,y),true,true);c.LineTo(new Point(x-w,y),true,false);c.LineTo(new Point(x,y+h),true,false);}
        }
        g.Freeze();
        dc.DrawGeometry(Shade,null,g);
    }
    static FormattedText Text(string s,double size,Brush brush,string family="Segoe UI Variable Text, Segoe UI")=>
        new(s,CultureInfo.CurrentUICulture,System.Windows.FlowDirection.LeftToRight,new Typeface(family),size,brush,1);

    // ── Snapping ──
    double Snapped(double t,HashSet<string> exclude){
        if(!editor!.Snap){snapAt=null;return Math.Max(0,t);}
        double threshold=9/editor.PxPerSec,best=t,dist=threshold;bool hit=false;
        IEnumerable<double> points=[0,editor.Playhead];
        foreach(var c in editor.Project.Clips)if(!exclude.Contains(c.Id))points=points.Append(c.Start).Append(c.End);
        foreach(var p in points){double d=Math.Abs(t-p);if(d<=dist){dist=d;best=p;hit=true;}}
        snapAt=hit?best:null;
        return Math.Max(0,best);
    }

    // ── Mouse ──
    bool dragging;
    Action<Point>? drag;
    (Clip clip,int lane)? HitClip(Point p){
        int lane=LaneAt(p.Y);
        if(lane<0)return null;
        var tr=editor!.Project.Tracks[lane];
        foreach(var c in editor.Project.Clips.Where(c=>c.TrackId==tr.Id).Reverse())if(ClipRect(c,lane).Contains(p))return (c,lane);
        return null;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){
        if(editor==null)return;
        Focus();
        var p=e.GetPosition(this);
        if(p.Y<Ruler){
            Scrubbing?.Invoke();
            editor.SetPlayhead(T(p.X));
            Begin(q=>editor.SetPlayhead(T(q.X)));
            e.Handled=true;return;
        }
        if(HitClip(p) is not var (clip,lane)){
            if(LaneAt(p.Y)>=0){editor.Select([]);editor.SetPlayhead(T(p.X));}
            return;
        }
        if(editor.Track(clip.TrackId)?.Locked==true)return;
        if(editor.Tool=="razor"){editor.SplitAt(clip.Id,T(p.X));e.Handled=true;return;}
        bool linked=(Keyboard.Modifiers&ModifierKeys.Alt)==0;
        if((Keyboard.Modifiers&ModifierKeys.Shift)!=0)editor.Select(editor.Selected.Append(clip.Id).ToList(),linked);
        else if(!editor.Selected.Contains(clip.Id))editor.Select([clip.Id],linked);
        var r=ClipRect(clip,lane);
        double edge=Math.Min(8,r.Width/4);
        if(p.X-r.Left<=edge)Trim(clip,true,p);
        else if(r.Right-p.X<=edge)Trim(clip,false,p);
        else Move(clip,p);
        e.Handled=true;
    }
    void Begin(Action<Point> move){drag=move;dragging=true;CaptureMouse();}
    protected override void OnMouseMove(MouseEventArgs e){
        var p=e.GetPosition(this);
        if(drag!=null&&IsMouseCaptured){drag(p);return;}
        if(editor==null)return;
        if(editor.Tool=="razor"){razorAt=p.Y>Ruler?p.X:null;Cursor=Cursors.IBeam;InvalidateVisual();return;}
        if(HitClip(p) is var (c,lane)){
            var r=ClipRect(c,lane);double edge=Math.Min(8,r.Width/4);
            Cursor=p.X-r.Left<=edge||r.Right-p.X<=edge?Cursors.SizeWE:Cursors.Arrow;
        }else Cursor=Cursors.Arrow;
    }
    protected override void OnMouseLeave(MouseEventArgs e){if(razorAt!=null){razorAt=null;InvalidateVisual();}}
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){
        if(drag!=null){drag=null;dragging=false;ReleaseMouseCapture();snapAt=null;InvalidateVisual();ExtentChanged?.Invoke();}
    }
    // Move the selection; one clip or one linked pair can also change tracks (V1 with A1, V2 with A2).
    void Move(Clip primary,Point down){
        var moving=editor!.Selected.Select(editor.Clip).Where(c=>c!=null&&editor.Track(c.TrackId)?.Locked!=true).Cast<Clip>().ToList();
        if(moving.Count==0)return;
        var exclude=moving.Select(c=>c.Id).ToHashSet();
        var initial=moving.ToDictionary(c=>c.Id,c=>c.Start);
        bool history=false;
        bool pair=moving.Count==1||moving.Count==2&&primary.LinkId!=null&&moving.All(c=>c.LinkId==primary.LinkId);
        Begin(p=>{
            double dx=p.X-down.X,dy=p.Y-down.Y;
            if(!history&&(Math.Abs(dx)>2||Math.Abs(dy)>2)){editor.PushHistory();history=true;}
            if(!history)return;
            double start=Snapped(Math.Max(0,initial[primary.Id]+dx/editor.PxPerSec),exclude);
            double dt=start-initial[primary.Id];
            foreach(var c in moving)c.Start=Math.Max(0,initial[c.Id]+dt);
            int lane=LaneAt(p.Y);
            if(pair&&lane>=0){
                var target=editor.Project.Tracks[lane];
                if(target.Type==(primary.Type=="audio"?"audio":"video")&&!target.Locked){
                    primary.TrackId=target.Id;
                    if(moving.Count==2&&moving.First(c=>c!=primary) is var partner){
                        var paired=target.Id switch{"V2"=>"A2","V1"=>"A1","A2"=>"V2","A1"=>"V1",_=>null};
                        if(paired!=null&&editor.Track(paired)?.Locked!=true)partner.TrackId=paired;
                    }
                }
            }
            editor.Emit("project");
        });
    }
    // Trim an edge of the clip and its linked partner: not before the source's first frame, not under 0.1 s.
    void Trim(Clip primary,bool left,Point down){
        var targets=primary.LinkId!=null?editor!.Project.Clips.Where(c=>c.LinkId==primary.LinkId&&editor.Track(c.TrackId)?.Locked!=true).ToList():[primary];
        var exclude=targets.Select(c=>c.Id).ToHashSet();
        var initial=targets.ToDictionary(c=>c.Id,c=>(c.Start,c.Duration,c.SourceIn,SourceDuration:c.SourceDuration>0?c.SourceDuration:600));
        var pi=initial[primary.Id];
        bool history=false;
        Begin(p=>{
            double dx=p.X-down.X;
            if(!history&&Math.Abs(dx)>2){editor!.PushHistory();history=true;}
            if(!history)return;
            double dt=dx/editor!.PxPerSec,speed=primary.Speed==0?1:primary.Speed;
            if(left){
                double delta=Snapped(Math.Max(0,pi.Start+dt),exclude)-pi.Start;
                delta=Math.Clamp(delta,-(pi.SourceIn/speed),pi.Duration-0.1);
                foreach(var c in targets){
                    var i=initial[c.Id];double sp=c.Speed==0?1:c.Speed;
                    c.Start=Math.Max(0,i.Start+delta);c.Duration=Math.Max(0.1,i.Duration-delta);c.SourceIn=Math.Max(0,i.SourceIn+delta*sp);
                }
            }else{
                double end=Snapped(Math.Max(pi.Start+0.1,pi.Start+pi.Duration+dt),exclude);
                double max=primary.Type is "title" or "image"?600:Math.Max(0.1,(pi.SourceDuration-pi.SourceIn)/speed);
                double dur=Math.Clamp(end-pi.Start,0.1,max);
                foreach(var c in targets)c.Duration=dur;
            }
            editor.Emit("project");
        });
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e){
        if(editor==null)return;
        if((Keyboard.Modifiers&ModifierKeys.Control)!=0){
            // Zoom around the pointer.
            var x=e.GetPosition(this).X;double at=T(x);
            editor.SetZoom(editor.PxPerSec*(e.Delta>0?1.15:0.87));
            Offset=at*editor.PxPerSec-x;
        }else Offset-=e.Delta*0.6;
        e.Handled=true;
    }
    // Files dragged from the media pool (or File Explorer) land where they are dropped.
    protected override void OnDragOver(DragEventArgs e){
        e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)||e.Data.GetDataPresent("FramewayMedia")?DragDropEffects.Copy:DragDropEffects.None;
        var p=e.GetPosition(this);snapAt=editor!=null&&editor.Snap?Snapped(T(p.X),[]):null;InvalidateVisual();
        e.Handled=true;
    }
    protected override void OnDragLeave(DragEventArgs e){snapAt=null;InvalidateVisual();}
    protected override void OnDrop(DragEventArgs e){
        if(editor==null)return;
        var p=e.GetPosition(this);int lane=LaneAt(p.Y);
        var track=lane>=0?editor.Project.Tracks[lane].Id:"V1";
        double t=editor.Snap?Snapped(T(p.X),[]):T(p.X);snapAt=null;
        var paths=e.Data.GetData("FramewayMedia") is string one?[one]:e.Data.GetData(DataFormats.FileDrop) as string[]??[];
        foreach(var path in paths)DropMedia?.Invoke(path,track,t);
        InvalidateVisual();
    }
}
