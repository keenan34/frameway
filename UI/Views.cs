using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Brushes=System.Windows.Media.Brushes;
using Size=System.Windows.Size;
using DataFormats=System.Windows.DataFormats;
using DragDropEffects=System.Windows.DragDropEffects;
using DragEventArgs=System.Windows.DragEventArgs;
using KeyEventArgs=System.Windows.Input.KeyEventArgs;
using Orientation=System.Windows.Controls.Orientation;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using Button=System.Windows.Controls.Button;
using Point=System.Windows.Point;
using UserControl=System.Windows.Controls.UserControl;
namespace Frameway.UI;

static class Views {
    public static void Act(object sender){
        if(sender is FrameworkElement f&&f.Tag is string name&&f.DataContext is PlayerState p)p.Act?.Invoke(name,f);
    }
    public static void Pick(object sender){
        if(sender is FrameworkElement {DataContext:Shot s}&&State(sender) is {} p)p.Pick?.Invoke(s.Index);
    }
    // Item templates carry a Shot as their DataContext, so walk up to the view that holds the state.
    static PlayerState? State(object sender){
        for(var d=sender as DependencyObject;d!=null;d=VisualTreeHelper.GetParent(d))
            if(d is UserControl {DataContext:PlayerState p})return p;
        return null;
    }
    public static void Dragging(DragEventArgs e){
        e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;
        e.Handled=true;
    }
    public static void Dropped(object sender,DragEventArgs e){
        if(e.Data.GetData(DataFormats.FileDrop) is string[] files&&files.Length>0&&sender is FrameworkElement {DataContext:PlayerState p})p.Open?.Invoke(files);
    }
}

public partial class AdjustView {
    public AdjustView(){
        InitializeComponent();
        Exposure.Moved+=(f,_)=>(DataContext as PlayerState)?.Adjust?.Invoke("exposure",f);
        Contrast.Moved+=(f,_)=>(DataContext as PlayerState)?.Adjust?.Invoke("contrast",f);
        Saturation.Moved+=(f,_)=>(DataContext as PlayerState)?.Adjust?.Invoke("saturation",f);
        Strength.Moved+=(f,done)=>(DataContext as PlayerState)?.Adjust?.Invoke(done?"strength-done":"strength",f);
    }
    void Act(object s,RoutedEventArgs e)=>Views.Act(s);
}

public partial class TransportView {
    public TransportView(){
        InitializeComponent();
        Seek.Moved+=(f,final)=>(DataContext as PlayerState)?.Seek?.Invoke(f,final);
        Level.Moved+=(f,_)=>(DataContext as PlayerState)?.Volume?.Invoke(f);
    }
    public Scrubber Timeline=>Seek;
    public Scrubber Volume=>Level;
    void Act(object s,RoutedEventArgs e)=>Views.Act(s);
    void Menu(object s,MouseButtonEventArgs e){
        if(s is FrameworkElement f&&DataContext is PlayerState p){p.Act?.Invoke("tools",f);e.Handled=true;}
    }
    void CaptionStyle(object s,MouseButtonEventArgs e){
        if(s is FrameworkElement f&&DataContext is PlayerState p){p.Act?.Invoke("caption-style",f);e.Handled=true;}
    }
}

public partial class StripView {
    public StripView(){InitializeComponent();}
    void Pick(object s,MouseButtonEventArgs e)=>Views.Pick(s);
}

public partial class ToastView {
    public ToastView(){InitializeComponent();}
}

public partial class InfoView {
    public InfoView(){InitializeComponent();}
}

public partial class HomeView {
    public HomeView(){InitializeComponent();}
    void Act(object s,RoutedEventArgs e)=>Views.Act(s);
    void OpenRecent(object s,RoutedEventArgs e){
        if(s is FrameworkElement {Tag:string path}&&DataContext is PlayerState p)p.Open?.Invoke([path]);
    }
    void Dragging(object s,DragEventArgs e)=>Views.Dragging(e);
    void Dropped(object s,DragEventArgs e)=>Views.Dropped(this,e);
}

// Picks the template for each explorer row: section caption, folder row or clip row.
public sealed class RowTemplates:DataTemplateSelector {
    public DataTemplate? Section{get;set;}
    public DataTemplate? Folders{get;set;}
    public DataTemplate? Clips{get;set;}
    public override DataTemplate? SelectTemplate(object item,DependencyObject container)=>item switch{
        SectionRow=>Section,FolderRow=>Folders,ClipRow=>Clips,_=>null};
}

// The media explorer: folders (as contact-sheet tiles) above the clips of the folder being browsed.
public partial class GalleryView {
    const double SectionH=36,MinTile=140,MaxTile=360;
    double tile=208;
    double TileW=>tile+12;
    double RowH=>Math.Round(tile*9/16)+28+12;
    FolderCard[] folders=[];
    Shot[] shots=[];
    int columns,current=-1;
    ScrollViewer? scroll;
    public GalleryView(){
        InitializeComponent();
        SizeChanged+=(_,_)=>Reflow(false);
        Loaded+=(_,_)=>{if(State is {} p)Resize(p.TileWidth,false);SizeBar.Value=(tile-MinTile)/(MaxTile-MinTile);Reflow(true);};
        SizeBar.Moved+=(f,final)=>{Resize(MinTile+f*(MaxTile-MinTile),true);State?.TileSized?.Invoke(tile,final);};
    }
    public void Load(FolderCard[] dirs,Shot[] items,int now,string empty="Nothing to show here. Open a folder above, or go up a level."){
        folders=dirs;shots=items;current=now;columns=0;
        Empty.Text=empty;
        Empty.Visibility=dirs.Length==0&&items.Length==0?Visibility.Visible:Visibility.Collapsed;
        Reflow(true);
    }
    // Thumbnails keep a 16:9 frame at every size; the rows are rebuilt around the clip at the top of the view.
    void Resize(double width,bool keepPlace){
        width=Math.Round(Math.Clamp(width,MinTile,MaxTile));
        if(width==tile&&columns>0)return;
        double from=scroll is {ExtentHeight:>0} s?s.VerticalOffset/s.ExtentHeight:0;
        tile=width;
        Resources["TileWidth"]=tile;
        Resources["ThumbHeight"]=new GridLength(Math.Round(tile*9/16));
        if(!keepPlace)return;
        columns=0;Reflow(false);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{if(scroll!=null)scroll.ScrollToVerticalOffset(from*scroll.ExtentHeight);});
    }
    // Folder contact sheets clip to the tile's rounded corners at whatever size the tile is.
    void ClipSheet(object s,SizeChangedEventArgs e){
        if(s is FrameworkElement f)f.Clip=new RectangleGeometry(new Rect(e.NewSize),4,4);
    }
    void Reflow(bool jump){
        double w=Rows.ActualWidth;
        if(w<=0)return;
        int c=Math.Max(1,(int)((w-48)/TileW));
        double side=Math.Max(16,(w-14-c*TileW)/2);
        Rows.Padding=new Thickness(side,0,side-14>0?side-14:0,16);
        if(c==columns&&!jump)return;
        double top=scroll?.VerticalOffset??0;
        columns=c;
        var rows=new List<object>();
        double offset=0,target=0;
        if(folders.Length>0){
            rows.Add(new SectionRow(folders.All(f=>f.Drive)?"Drives":"Folders"));offset+=SectionH;
            for(int i=0;i<folders.Length;i+=c){rows.Add(new FolderRow(folders[i..Math.Min(folders.Length,i+c)]));offset+=RowH;}
        }
        if(shots.Length>0){
            if(folders.Length>0){rows.Add(new SectionRow("Clips"));offset+=SectionH;}
            for(int i=0;i<shots.Length;i+=c){
                if(current>=i&&current<i+c)target=offset;
                rows.Add(new ClipRow(shots[i..Math.Min(shots.Length,i+c)]));offset+=RowH;
            }
        }
        Rows.ItemsSource=rows;
        // A fresh folder opens at the top, or one row above the clip that is playing; a resize keeps its place.
        double to=jump?(current>=0?Math.Max(0,target-RowH):0):top;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{
            scroll??=Rows.Template.FindName("Scroll",Rows) as ScrollViewer;
            scroll?.ScrollToVerticalOffset(to);
        });
    }
    PlayerState? State=>DataContext as PlayerState;
    void Act(object s,RoutedEventArgs e)=>Views.Act(s);
    void Pick(object s,MouseButtonEventArgs e){
        if(s is FrameworkElement {DataContext:Shot shot})State?.PickBrowsed?.Invoke(shot.Index);
    }
    void OpenFolder(object s,MouseButtonEventArgs e){
        if(s is FrameworkElement {DataContext:FolderCard card})State?.Browse?.Invoke(card.Path);
    }
    void Crumb(object s,RoutedEventArgs e){
        if(s is FrameworkElement {DataContext:Crumb crumb})State?.Browse?.Invoke(crumb.Path);
    }
    // Tiles ask for their pictures when they are loaded on screen (scrolling creates new tiles),
    // which puts what you are looking at at the front of the queue.
    void Realized(object s,RoutedEventArgs e){
        if(s is FrameworkElement {DataContext:Shot {Waiting:true} shot})State?.WantFile?.Invoke(shot.Path);
    }
    void FolderRealized(object s,RoutedEventArgs e){
        if(s is FrameworkElement {DataContext:FolderCard {Requested:false} card}){card.Requested=true;State?.WantFolder?.Invoke(card);}
    }
    void Pressed(object s,KeyEventArgs e){
        if(State is not {} p)return;
        if(e.Key is Key.Escape or Key.G){p.Act?.Invoke("gallery",null);e.Handled=true;}
        else if(e.Key==Key.Back||e.Key==Key.Up&&Keyboard.Modifiers==ModifierKeys.Alt){p.Act?.Invoke("up",null);e.Handled=true;}
    }
    void Dragging(object s,DragEventArgs e)=>Views.Dragging(e);
    void Dropped(object s,DragEventArgs e)=>Views.Dropped(this,e);
}

// Keyboard shortcuts as a Windows 11 dialog card instead of a message box.
sealed class Shortcuts:Window {
    static readonly (string[] keys,string what)[] Rows=[
        (["Space"],"Play, pause or start a slideshow"),
        (["←","→"],"Previous or next item"),
        (["Scroll"],"Previous or next item"),
        (["J","L"],"Back or forward 5 seconds"),
        ([",","."],"Step one frame"),
        (["↑","↓"],"Volume"),
        (["M"],"Mute"),
        (["Enter"],"Full screen"),
        (["Esc"],"Leave full screen or gallery"),
        (["G"],"Gallery"),
        (["T"],"Pin thumbnails"),
        (["F"],"Favorite"),
        (["I"],"Clip info"),
        (["S"],"Save frame as JPEG (2 MB max)"),
        (["R"],"Rotate 90°"),
        (["B"],"Compare LUT with original"),
        (["A"],"Exposure, contrast and saturation"),
        (["C"],"Captions (made on this PC the first time)"),
        (["E"],"Edit: open the clip in Frameway Edit"),
        (["[","]"],"Exposure down or up ⅓ stop"),
        (["Ctrl","Scroll"],"Zoom, then drag to pan"),
        (["0"],"Fit to window"),
    ];
    public Shortcuts(IntPtr owner,Rect area){
        WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;SizeToContent=SizeToContent.WidthAndHeight;WindowStartupLocation=WindowStartupLocation.Manual;
        UseLayoutRounding=true;
        new System.Windows.Interop.WindowInteropHelper(this).Owner=owner;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);

        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(240)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(28)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(240)});
        int half=(Rows.Length+1)/2;
        for(int i=0;i<half;i++)grid.RowDefinitions.Add(new RowDefinition{Height=new GridLength(34)});
        for(int i=0;i<Rows.Length;i++){
            int col=i<half?0:3,row=i%half;
            var caps=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,14,0)};
            foreach(var k in Rows[i].keys)caps.Children.Add(Cap(k));
            var text=Text(Rows[i].what,13,"TextSecondary");text.VerticalAlignment=VerticalAlignment.Center;
            Grid.SetRow(caps,row);Grid.SetColumn(caps,col);Grid.SetRow(text,row);Grid.SetColumn(text,col+1);
            grid.Children.Add(caps);grid.Children.Add(text);
        }
        var close=new IconButton{Content="\uE8BB",FontSize=12,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,-8,-12,0)};
        close.Click+=(_,_)=>Close();
        var title=Text("Keyboard shortcuts",20,"TextPrimary","FontDisplay");title.FontWeight=FontWeights.SemiBold;
        var note=Text("Right-click the picture for color, framing guides and desqueeze.",12,"TextTertiary");note.Margin=new Thickness(0,16,0,0);
        var head=new Grid{Margin=new Thickness(0,0,0,16)};head.Children.Add(title);head.Children.Add(close);
        var body=new StackPanel();body.Children.Add(head);body.Children.Add(grid);body.Children.Add(note);

        var card=new Border{CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),Padding=new Thickness(24,20,24,20),Child=body};
        card.SetResourceReference(Border.BackgroundProperty,"Flyout");
        card.SetResourceReference(Border.BorderBrushProperty,"GlassStroke");
        var shadow=new Border{CornerRadius=new CornerRadius(8),Background=Brushes.Black,
            Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=32,ShadowDepth=8,Direction=270,Opacity=0.5}};
        var root=new Grid{Margin=new Thickness(32),RenderTransformOrigin=new Point(.5,.5),RenderTransform=new ScaleTransform(.96,.96)};
        root.Children.Add(shadow);root.Children.Add(card);
        Content=root;

        Loaded+=(_,_)=>{
            Left=area.X+(area.Width-ActualWidth)/2;Top=area.Y+(area.Height-ActualHeight)/2;
            var scale=(ScaleTransform)root.RenderTransform;
            var grow=new DoubleAnimation(1,Motion.Enter){EasingFunction=Motion.Decelerate};
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,grow);scale.BeginAnimation(ScaleTransform.ScaleYProperty,grow);
            root.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,Motion.Enter){EasingFunction=Motion.Decelerate});
        };
        KeyDown+=(_,e)=>{if(e.Key==Key.Escape)Close();};
        long born=Environment.TickCount64;
        Deactivated+=(_,_)=>{if(IsVisible&&Environment.TickCount64-born>400)Close();};
        MouseLeftButtonDown+=(_,e)=>{if(e.OriginalSource==this)Close();};
    }
    static Border Cap(string key){
        var b=new Border{CornerRadius=new CornerRadius(4),BorderThickness=new Thickness(1),Padding=new Thickness(7,2,7,3),MinWidth=26,Margin=new Thickness(0,0,4,0),
            Child=new TextBlock{Text=key,FontSize=12,HorizontalAlignment=HorizontalAlignment.Center}};
        b.SetResourceReference(Border.BackgroundProperty,"ControlFill");
        b.SetResourceReference(Border.BorderBrushProperty,"ControlStroke");
        ((TextBlock)b.Child).SetResourceReference(TextBlock.ForegroundProperty,"TextPrimary");
        ((TextBlock)b.Child).SetResourceReference(TextBlock.FontFamilyProperty,"FontText");
        return b;
    }
    static TextBlock Text(string s,double size,string brush,string font="FontText"){
        var t=new TextBlock{Text=s,FontSize=size};
        t.SetResourceReference(TextBlock.ForegroundProperty,brush);
        t.SetResourceReference(TextBlock.FontFamilyProperty,font);
        return t;
    }
}
