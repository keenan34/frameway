using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frameway.Edit;
using Clip=Frameway.Edit.Clip;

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

// The editor's program monitor (CutLite's renderFrame): the sequence frame, letterboxed into the panel,
// with every active layer drawn bottom to top at its position, scale, crop and opacity, and titles laid
// out the way the export's drawtext places them (same size rule, box and alignment).
sealed class Monitor:FrameworkElement {
    Editor? editor;
    Playback? playback;
    readonly Dictionary<string,(WriteableBitmap bitmap,int index,FrameStream stream)> surfaces=[];
    public void Attach(Editor e,Playback p){editor=e;playback=p;p.Redraw+=InvalidateVisual;}
    // The frame on screen, for the histogram: BGRA bytes of the top video layer.
    public (byte[] pixels,int width,int height)? Shown{get;private set;}

    // Where the sequence frame sits inside the panel, in device-independent pixels.
    public Rect Frame{get{
        if(editor==null)return Rect.Empty;
        double W=editor.Project.Width,H=editor.Project.Height,s=Math.Min(ActualWidth/W,ActualHeight/H);
        return new Rect((ActualWidth-W*s)/2,(ActualHeight-H*s)/2,W*s,H*s);
    }}
    protected override void OnRender(DrawingContext dc){
        dc.DrawRectangle(Brushes.Black,null,new Rect(RenderSize));
        if(editor==null||playback==null)return;
        var frame=Frame;
        // Ask for pictures at the size they are shown, in device pixels, in steps of 160 px (960 to 2560).
        var dpi=VisualTreeHelper.GetDpi(this);
        int want=(int)Math.Clamp(Math.Ceiling(Math.Max(frame.Width*dpi.DpiScaleX,frame.Height*dpi.DpiScaleY)/160)*160,960,2560);
        if(double.IsFinite(want)&&want!=FrameStream.MaxSide&&!playback.Playing){FrameStream.MaxSide=want;playback.Refresh();}
        double W=editor.Project.Width,H=editor.Project.Height,k=frame.Width/W;
        double t=editor.Playhead;
        dc.PushClip(new RectangleGeometry(frame));
        var used=new HashSet<string>();
        (byte[],int,int)? shown=null;
        foreach(var (clip,stream) in playback.Layers(t)){
            double alpha=Playback.Alpha(clip,t);
            if(alpha<=0.002)continue;
            dc.PushOpacity(alpha);
            if(clip.Type=="title")Title(dc,clip,frame,k,W,H);
            else if(stream?.Frame is {} pixels){
                used.Add(clip.Id);
                var bitmap=Surface(clip.Id,stream,pixels);
                if(clip.Type=="video")shown=(pixels,stream.Width,stream.Height);
                var c=clip.Crop??new Crop();
                double cL=Math.Clamp(c.Left,0,45)/100,cR=Math.Clamp(c.Right,0,45)/100,cT=Math.Clamp(c.Top,0,45)/100,cB=Math.Clamp(c.Bottom,0,45)/100;
                double sw=Math.Max(1,stream.Width*(1-cL-cR)),sh=Math.Max(1,stream.Height*(1-cT-cB));
                double fit=Math.Min(W/sw,H/sh)*Math.Clamp(clip.Scale==0?1:clip.Scale,0.1,4);
                double dw=sw*fit,dh=sh*fit,dx=(W-dw)/2+clip.PosX/100*W,dy=(H-dh)/2+clip.PosY/100*H;
                var brush=new ImageBrush(bitmap){Viewbox=new Rect(cL,cT,1-cL-cR,1-cT-cB),Stretch=Stretch.Fill};
                RenderOptions.SetBitmapScalingMode(brush,playback.Playing?BitmapScalingMode.Linear:BitmapScalingMode.HighQuality);
                dc.DrawRectangle(brush,null,new Rect(frame.X+dx*k,frame.Y+dy*k,dw*k,dh*k));
            }
            dc.Pop();
        }
        dc.Pop();
        foreach(var id in surfaces.Keys.Where(id=>!used.Contains(id)).ToList())surfaces.Remove(id);
        Shown=shown;
        if(playback.Status!=""){
            var text=Text(playback.Status,13,Brushes.White,FontWeights.Normal,"Segoe UI",frame.Width*0.8);
            text.TextAlignment=TextAlignment.Center;
            dc.DrawText(text,new Point(frame.X+frame.Width/2,frame.Y+frame.Height/2-text.Height/2));
        }
    }
    // One WriteableBitmap per clip on screen, refreshed only when its stream moves to a new frame.
    WriteableBitmap Surface(string id,FrameStream stream,byte[] pixels){
        if(!surfaces.TryGetValue(id,out var s)||s.stream!=stream||s.bitmap.PixelWidth!=stream.Width||s.bitmap.PixelHeight!=stream.Height)
            s=(new WriteableBitmap(stream.Width,stream.Height,96,96,PixelFormats.Bgr32,null),-2,stream);
        if(s.index!=stream.Index){
            s.bitmap.WritePixels(new Int32Rect(0,0,stream.Width,stream.Height),pixels,stream.Width*4,0);
            s.index=stream.Index;
        }
        surfaces[id]=s;
        return s.bitmap;
    }
    // Titles as the export draws them: size scales with frame height, box border a quarter of the size.
    static void Title(DrawingContext dc,Clip clip,Rect frame,double k,double W,double H){
        var cfg=clip.Text??new TitleText();
        double size=Math.Max(12,Math.Round((cfg.FontSize==0?54:cfg.FontSize)*(H/1080)));
        var color=Brush(cfg.Color,1);
        var text=Text(string.IsNullOrEmpty(cfg.Content)?"Title":cfg.Content,size*k,color,FontWeights.Normal,cfg.FontFamily,double.PositiveInfinity);
        double px=clip.PosX/100*W*k,py=clip.PosY/100*H*k;
        double x=cfg.Align switch{"left"=>frame.X+frame.Width*0.08+px,"right"=>frame.X+frame.Width*0.92-text.Width+px,_=>frame.X+(frame.Width-text.Width)/2+px};
        double y=frame.Y+(frame.Height-text.Height)/2+py;
        if(cfg.BgEnabled){
            double pad=Math.Round(size*0.25)*k;
            dc.DrawRectangle(Brush(cfg.BgColor,Math.Clamp(cfg.BgOpacity,0,1)),null,new Rect(x-pad,y-pad,text.Width+2*pad,text.Height+2*pad));
        }
        dc.DrawText(text,new Point(x,y));
    }
    static FormattedText Text(string s,double size,Brush brush,FontWeight weight,string family,double max){
        var t=new FormattedText(s,CultureInfo.CurrentUICulture,System.Windows.FlowDirection.LeftToRight,
            new Typeface(new FontFamily(family+", Segoe UI"),FontStyles.Normal,weight,FontStretches.Normal),Math.Max(1,size),brush,1);
        if(double.IsFinite(max))t.MaxTextWidth=Math.Max(1,max);
        return t;
    }
    public static SolidColorBrush Brush(string? hex,double alpha){
        var clean=(hex??"#ffffff").TrimStart('#');
        if(clean.Length==3)clean=string.Concat(clean.Select(c=>$"{c}{c}"));
        clean=clean.PadRight(6,'f')[..6];
        try{
            var b=new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha*255),Convert.ToByte(clean[..2],16),Convert.ToByte(clean[2..4],16),Convert.ToByte(clean[4..6],16)));
            b.Freeze();return b;
        }catch{return Brushes.White;}
    }
}
