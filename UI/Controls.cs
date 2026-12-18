using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Brush=System.Windows.Media.Brush;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
using Pen=System.Windows.Media.Pen;
using Border=System.Windows.Controls.Border;
using TextBlock=System.Windows.Controls.TextBlock;
using MouseEventArgs=System.Windows.Input.MouseEventArgs;
namespace Frameway.UI;

// Button with an "on" state (accent glyph), used for toggles like favorite or pinned thumbnails.
public class IconButton:System.Windows.Controls.Button {
    public static readonly DependencyProperty IsOnProperty=DependencyProperty.Register(nameof(IsOn),typeof(bool),typeof(IconButton));
    public bool IsOn{get=>(bool)GetValue(IsOnProperty);set=>SetValue(IsOnProperty,value);}
}

// Windows 11 slider: 4 px track, 20 px thumb whose accent dot grows on hover and shrinks while pressed.
public class Scrubber:FrameworkElement {
    public static readonly DependencyProperty ValueProperty=DependencyProperty.Register(nameof(Value),typeof(double),typeof(Scrubber),
        new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender|FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static readonly DependencyProperty FillProperty=DependencyProperty.Register(nameof(Fill),typeof(Brush),typeof(Scrubber),
        new FrameworkPropertyMetadata(Brushes.White,FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty DotProperty=DependencyProperty.Register("Dot",typeof(double),typeof(Scrubber),
        new FrameworkPropertyMetadata(6d,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Value{get=>(double)GetValue(ValueProperty);set=>SetValue(ValueProperty,value);}
    public Brush Fill{get=>(Brush)GetValue(FillProperty);set=>SetValue(FillProperty,value);}
    public double WheelStep{get;set;}
    public Func<double,string>? Label;
    public event Action<double,bool>? Moved;
    const double Knob=10;
    static readonly Brush Rail=Freeze(new SolidColorBrush(Color.FromArgb(0x5C,255,255,255)));
    static readonly Brush Ring=Freeze(new SolidColorBrush(Color.FromRgb(0x45,0x45,0x45)));
    static readonly Pen Edge=Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x17,255,255,255)),1));
    bool drag;
    Popup? chip;
    TextBlock? chipText;
    static T Freeze<T>(T f) where T:Freezable{f.Freeze();return f;}
    protected override void OnRender(DrawingContext dc){
        double w=ActualWidth,cy=ActualHeight/2,x=Knob+(w-2*Knob)*Math.Clamp(Value,0,1);
        if(w<2*Knob)return;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        dc.DrawRoundedRectangle(Rail,null,new Rect(0,cy-2,w,4),2,2);
        dc.DrawRoundedRectangle(Fill,null,new Rect(0,cy-2,x,4),2,2);
        dc.DrawEllipse(Ring,Edge,new Point(x,cy),Knob,Knob);
        double dot=(double)GetValue(DotProperty);
        dc.DrawEllipse(Fill,null,new Point(x,cy),dot,dot);
    }
    void Grow(double to)=>BeginAnimation(DotProperty,new DoubleAnimation(to,Motion.Hover){EasingFunction=Motion.Point});
    double At(MouseEventArgs e)=>Math.Clamp((e.GetPosition(this).X-Knob)/Math.Max(1,ActualWidth-2*Knob),0,1);
    void Emit(double f,bool final){SetCurrentValue(ValueProperty,f);Moved?.Invoke(f,final);}
    protected override void OnMouseEnter(MouseEventArgs e){base.OnMouseEnter(e);if(!drag)Grow(7);}
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);if(!drag)Grow(6);HideChip();}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){
        base.OnMouseLeftButtonDown(e);
        if(!IsEnabled)return;
        drag=true;CaptureMouse();Grow(5);Emit(At(e),false);e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e){
        base.OnMouseMove(e);
        if(drag)Emit(At(e),false);
        ShowChip(e);
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){
        base.OnMouseLeftButtonUp(e);
        if(!drag)return;
        drag=false;ReleaseMouseCapture();Grow(IsMouseOver?7:6);Emit(At(e),true);e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){
        base.OnLostMouseCapture(e);
        if(drag){drag=false;Grow(6);Moved?.Invoke(Value,true);}
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e){
        if(WheelStep<=0||!IsEnabled){base.OnMouseWheel(e);return;}
        Emit(Math.Clamp(Value+Math.Sign(e.Delta)*WheelStep,0,1),true);e.Handled=true;
    }
    void ShowChip(MouseEventArgs e){
        if(Label==null||!IsEnabled)return;
        if(chip==null){
            chipText=new TextBlock{FontSize=12,Foreground=Brushes.White};
            chipText.SetResourceReference(TextBlock.FontFamilyProperty,"FontSmall");
            var face=new Border{CornerRadius=new CornerRadius(4),Padding=new Thickness(8,4,8,5),Child=chipText,BorderThickness=new Thickness(1)};
            face.SetResourceReference(Border.BackgroundProperty,"Flyout");
            face.SetResourceReference(Border.BorderBrushProperty,"GlassStroke");
            chip=new Popup{Child=face,AllowsTransparency=true,PlacementTarget=this,Placement=PlacementMode.Relative,IsHitTestVisible=false};
        }
        double f=At(e);
        chipText!.Text=Label(f);
        chip.Child.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        var size=chip.Child.DesiredSize;
        chip.HorizontalOffset=Knob+(ActualWidth-2*Knob)*f-size.Width/2;
        chip.VerticalOffset=-size.Height-2;
        chip.IsOpen=true;
    }
    public void HideChip(){if(chip!=null)chip.IsOpen=false;}
}

// Tooltips that work in windows that never activate (WPF's own ToolTip waits for activation).
public static class Hint {
    public static readonly DependencyProperty TextProperty=DependencyProperty.RegisterAttached("Text",typeof(string),typeof(Hint),new PropertyMetadata(null,Attach));
    public static string? GetText(DependencyObject o)=>(string?)o.GetValue(TextProperty);
    public static void SetText(DependencyObject o,string? v)=>o.SetValue(TextProperty,v);
    static Popup? pop;
    static TextBlock? label;
    static FrameworkElement? target;
    static DispatcherTimer? wait;
    static void Attach(DependencyObject d,DependencyPropertyChangedEventArgs e){
        if(d is not FrameworkElement f||e.OldValue!=null)return;
        f.MouseEnter+=(_,_)=>{target=f;Close();Timer().Start();};
        f.MouseLeave+=(_,_)=>{if(target==f)target=null;Close();};
        f.PreviewMouseDown+=(_,_)=>{target=null;Close();};
    }
    static DispatcherTimer Timer(){
        if(wait!=null)return wait;
        wait=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(550)};
        wait.Tick+=(_,_)=>{wait.Stop();Open();};
        return wait;
    }
    static void Open(){
        var t=target;
        if(t==null||!t.IsMouseOver||!t.IsVisible||string.IsNullOrEmpty(GetText(t)))return;
        if(pop==null){
            label=new TextBlock{FontSize=12,Foreground=Brushes.White};
            label.SetResourceReference(TextBlock.FontFamilyProperty,"FontText");
            var face=new Border{CornerRadius=new CornerRadius(4),Padding=new Thickness(8,5,8,6),Child=label,BorderThickness=new Thickness(1)};
            face.SetResourceReference(Border.BackgroundProperty,"Flyout");
            face.SetResourceReference(Border.BorderBrushProperty,"GlassStroke");
            pop=new Popup{Child=face,AllowsTransparency=true,IsHitTestVisible=false};
        }
        label!.Text=GetText(t);
        pop.Child.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        var size=pop.Child.DesiredSize;
        // Below the element in the top half of the screen, above it in the bottom half.
        bool below=UpperHalf(t);
        pop.PlacementTarget=t;
        pop.Placement=below?PlacementMode.Bottom:PlacementMode.Top;
        pop.HorizontalOffset=(t.ActualWidth-size.Width)/2;
        pop.VerticalOffset=below?6:-6;
        pop.Child.Opacity=0;
        pop.IsOpen=true;
        pop.Child.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(1,Motion.Hover));
    }
    public static void Close(){wait?.Stop();if(pop!=null)pop.IsOpen=false;}
    public static bool UpperHalf(UIElement e){
        var corner=e.PointToScreen(new Point(0,0));
        var screen=System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)corner.X,(int)corner.Y)).Bounds;
        return corner.Y<screen.Top+screen.Height/2;
    }
}

// Builds a Windows 11 style context menu from plain actions.
public sealed class Flyout {
    readonly System.Windows.Controls.ContextMenu menu=new();
    public Flyout Item(string text,Action act,bool check=false,string? keys=null,bool enabled=true){
        var i=new System.Windows.Controls.MenuItem{Header=text,IsChecked=check,InputGestureText=keys??"",IsEnabled=enabled};
        i.Click+=(_,_)=>act();
        menu.Items.Add(i);return this;
    }
    // One of a set (font, size, color…): the menu stays open and the checkmark moves, so choices can be compared.
    public Flyout Choice(string group,string text,Action act,bool check){
        var i=new System.Windows.Controls.MenuItem{Header=text,IsChecked=check,StaysOpenOnClick=true,Tag=group};
        i.Click+=(_,_)=>{
            foreach(var o in menu.Items.OfType<System.Windows.Controls.MenuItem>())if(Equals(o.Tag,group))o.IsChecked=o==i;
            act();
        };
        menu.Items.Add(i);return this;
    }
    // A choice that can also be taken off the list (loaded LUTs): an × shows while the row is hovered and
    // removes it without closing the menu. If it was the checked one, the group's first choice takes over.
    public Flyout Removable(string group,string text,Action act,bool check,string hint,Action remove){
        Choice(group,text,act,check);
        var item=(System.Windows.Controls.MenuItem)menu.Items[^1];
        var x=new IconButton{Content="\uE711",FontSize=10,Width=24,Height=24,Margin=new Thickness(0,-4,-8,-4),Opacity=0,
            HorizontalAlignment=System.Windows.HorizontalAlignment.Right,VerticalAlignment=System.Windows.VerticalAlignment.Center,Focusable=false};
        Hint.SetText(x,hint);
        var row=new System.Windows.Controls.Grid();
        row.Children.Add(new TextBlock{Text=text,Margin=new Thickness(0,0,36,0),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis});
        row.Children.Add(x);
        item.Header=row;
        item.MouseEnter+=(_,_)=>x.Opacity=1;
        item.MouseLeave+=(_,_)=>x.Opacity=0;
        x.Click+=(_,e)=>{
            e.Handled=true;Hint.Close();
            bool was=item.IsChecked;
            menu.Items.Remove(item);
            if(was&&menu.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(o=>Equals(o.Tag,group)) is {} first)first.IsChecked=true;
            remove();
        };
        return this;
    }
    // A slider row inside the menu (caption size): drag or scroll it; the menu stays open.
    public Flyout Slider(string label,double value,Func<double,string> text,Action<double,bool> moved,double step=0){
        var name=new TextBlock{Text=label,Width=52,VerticalAlignment=VerticalAlignment.Center};
        var shown=new TextBlock{Text=text(value),Width=40,Margin=new Thickness(10,0,0,0),TextAlignment=TextAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
        var bar=new Scrubber{Width=150,Height=28,Value=value,WheelStep=step,VerticalAlignment=VerticalAlignment.Center};
        bar.SetResourceReference(Scrubber.FillProperty,"Accent");
        bar.Moved+=(f,final)=>{shown.Text=text(f);moved(f,final);};
        var row=new System.Windows.Controls.StackPanel{Orientation=System.Windows.Controls.Orientation.Horizontal};
        row.Children.Add(name);row.Children.Add(bar);row.Children.Add(shown);
        menu.Items.Add(new System.Windows.Controls.MenuItem{Header=row,StaysOpenOnClick=true});
        return this;
    }
    // An on/off setting (bold, italic): the menu stays open and the checkmark flips.
    public Flyout Toggle(string text,Action act,bool check){
        var i=new System.Windows.Controls.MenuItem{Header=text,IsChecked=check,StaysOpenOnClick=true};
        i.Click+=(_,_)=>{i.IsChecked=!i.IsChecked;act();};
        menu.Items.Add(i);return this;
    }
    public Flyout Header(string text){
        var i=new System.Windows.Controls.MenuItem{Header=text};
        i.SetResourceReference(FrameworkElement.StyleProperty,"MenuHeader");
        menu.Items.Add(i);return this;
    }
    public Flyout Separator(){
        if(menu.Items.Count>0&&menu.Items[^1] is not System.Windows.Controls.Separator)menu.Items.Add(new System.Windows.Controls.Separator());
        return this;
    }
    public void Close(){menu.IsOpen=false;}
    public void Open(UIElement? at,Action closed){
        Hint.Close();
        var slide=new TranslateTransform();
        menu.RenderTransform=slide;
        if(at!=null){
            bool below=Hint.UpperHalf(at);
            menu.PlacementTarget=at;
            menu.Placement=below?PlacementMode.Bottom:PlacementMode.Top;
            menu.HorizontalOffset=-12; // the template keeps a 12 px margin for its shadow
            menu.VerticalOffset=below?0:8;
        }else menu.Placement=PlacementMode.MousePoint;
        bool up=menu.Placement==PlacementMode.Top;
        menu.Opened+=(_,_)=>{
            menu.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,Motion.Enter){EasingFunction=Motion.Decelerate});
            slide.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(up?8:-8,0,Motion.Enter){EasingFunction=Motion.Decelerate});
        };
        menu.Closed+=(_,_)=>closed();
        menu.IsOpen=true;
    }
}
