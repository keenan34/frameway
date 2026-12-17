using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Brush=System.Windows.Media.Brush;
using Rectangle=System.Windows.Shapes.Rectangle;
using Brushes=System.Windows.Media.Brushes;
using Size=System.Windows.Size;
using Border=System.Windows.Controls.Border;
using Grid=System.Windows.Controls.Grid;
using MouseEventArgs=System.Windows.Input.MouseEventArgs;
using MouseWheelEventArgs=System.Windows.Input.MouseWheelEventArgs;
namespace Frameway.UI;

// A floating glass card above the video. mpv draws into a child HWND, and nothing in the main
// window can paint over it, so each card is its own owned top-level window that never takes focus.
sealed class Overlay:Window {
    [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr h,ref Composition data);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h,int index,int value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int cy,uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int attribute,ref int value,int size);
    [StructLayout(LayoutKind.Sequential)] struct Accent {public int State,Flags,Color,Animation;}
    [StructLayout(LayoutKind.Sequential)] struct Composition {public int Attribute;public IntPtr Data;public int Size;}
    readonly TranslateTransform slide=new();
    readonly Grid root;
    readonly double travel;
    readonly DispatcherTimer frost=new(){Interval=TimeSpan.FromMilliseconds(90)};
    IntPtr hwnd;
    bool shown,blurred,glass=true;
    System.Drawing.Rectangle bounds,applied;
    public bool Showing=>shown;
    public event Action? Touched;
    public event Action<int>? Wheeled;
    public Overlay(IntPtr owner,FrameworkElement view,double travel=8){
        this.travel=travel;
        WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;
        ShowActivated=false;ShowInTaskbar=false;ResizeMode=ResizeMode.NoResize;Opacity=0;
        WindowStartupLocation=WindowStartupLocation.Manual;
        UseLayoutRounding=true;SnapsToDevicePixels=true;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        var card=new Border{CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1)};
        card.SetResourceReference(Border.BackgroundProperty,"GlassTint");
        card.SetResourceReference(Border.BorderBrushProperty,"GlassStroke");
        // A faint grain keeps flat tint from banding over dark footage, the same trick acrylic uses.
        root=new Grid{RenderTransform=slide};
        root.Children.Add(card);
        root.Children.Add(new Rectangle{Fill=Grain,RadiusX=8,RadiusY=8,IsHitTestVisible=false});
        root.Children.Add(view);
        Content=root;
        slide.Y=travel;
        frost.Tick+=(_,_)=>{frost.Stop();if(shown)Blur(true);};
        new WindowInteropHelper(this).Owner=owner;
        SourceInitialized+=(_,_)=>{
            hwnd=new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x08000080); // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            int round=2;DwmSetWindowAttribute(hwnd,33,ref round,4);    // DWMWCP_ROUND: antialiased 8 px corners
            int none=unchecked((int)0xFFFFFFFE);DwmSetWindowAttribute(hwnd,34,ref none,4); // the card draws its own stroke
            HwndSource.FromHwnd(hwnd).AddHook((IntPtr _,int msg,IntPtr _,IntPtr _,ref bool handled)=>{
                if(msg==0x21){handled=true;return 3;} // WM_MOUSEACTIVATE -> MA_NOACTIVATE
                return IntPtr.Zero;
            });
        };
    }
    static Brush? grain;
    static Brush Grain{get{
        if(grain!=null)return grain;
        const int n=64;var px=new byte[n*n*4];var r=new Random(7);
        for(int i=0;i<px.Length;i+=4){byte v=(byte)r.Next(256),a=(byte)r.Next(6);px[i]=px[i+1]=px[i+2]=(byte)(v*a/255);px[i+3]=a;}
        var bmp=BitmapSource.Create(n,n,96,96,PixelFormats.Pbgra32,null,px,n*4);
        var b=new ImageBrush(bmp){TileMode=TileMode.Tile,Viewport=new Rect(0,0,n,n),ViewportUnits=BrushMappingMode.Absolute,Stretch=Stretch.None};
        b.Freeze();return grain=b;
    }}
    public bool Glass{get=>glass;set{glass=value;if(!value)Blur(false);else if(shown)Blur(true);}}
    void Blur(bool on){
        on&=glass;
        if(blurred==on||hwnd==0)return;
        blurred=on;
        var accent=new Accent{State=on?3:0}; // ACCENT_ENABLE_BLURBEHIND
        int size=Marshal.SizeOf<Accent>();var p=Marshal.AllocHGlobal(size);
        try{
            Marshal.StructureToPtr(accent,p,false);
            var data=new Composition{Attribute=19,Data=p,Size=size}; // WCA_ACCENT_POLICY
            SetWindowCompositionAttribute(hwnd,ref data);
        }finally{Marshal.FreeHGlobal(p);}
    }
    public Size Desired(){root.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));return root.DesiredSize;}
    // Bounds are physical screen pixels, computed by the WinForms host.
    public void Place(System.Drawing.Rectangle r){
        if(r.Width<1||r.Height<1)return;
        bounds=r;
        if(hwnd==0){
            double dpi=VisualTreeHelper.GetDpi(this).DpiScaleX;
            Left=r.X/dpi;Top=r.Y/dpi;Width=r.Width/dpi;Height=r.Height/dpi;
            return;
        }
        if(applied==r)return;
        applied=r;
        SetWindowPos(hwnd,0,r.X,r.Y,r.Width,r.Height,0x0010|0x0004|0x0200); // NOACTIVATE | NOZORDER | NOOWNERZORDER
    }
    public void Reveal(){
        if(shown)return;
        shown=true;
        if(!IsVisible){Show();applied=default;Place(bounds);}
        // Blur switches on once the tint has some body, so it never pops in over a clear card.
        frost.Start();
        Animate(1,0,Motion.Enter,Motion.Decelerate);
    }
    public void Conceal(bool instant=false){
        if(!shown&&!instant)return;
        shown=false;frost.Stop();Blur(false);
        if(instant||!IsVisible){
            BeginAnimation(OpacityProperty,null);slide.BeginAnimation(TranslateTransform.YProperty,null);
            Opacity=0;slide.Y=travel;
            if(IsVisible)Hide();
            return;
        }
        Animate(0,travel,Motion.Exit,Motion.Accelerate,()=>{if(!shown)Hide();});
    }
    void Animate(double opacity,double offset,Duration time,IEasingFunction ease,Action? done=null){
        var fade=new DoubleAnimation(opacity,time){EasingFunction=ease};
        if(done!=null)fade.Completed+=(_,_)=>done();
        BeginAnimation(OpacityProperty,fade);
        slide.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(offset,time){EasingFunction=ease});
    }
    protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);Touched?.Invoke();}
    protected override void OnMouseWheel(MouseWheelEventArgs e){base.OnMouseWheel(e);if(!e.Handled)Wheeled?.Invoke(e.Delta);}
}
