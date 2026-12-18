using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Frameway.Edit;
using Clip=Frameway.Edit.Clip;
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

// The side panel (Inspector, Color, Mixer) and the export card, built in code because they follow the
// selection. Sliders are Frameway's Scrubber; a drag is one undo step.
public partial class EditorView {
    bool dragging;
    readonly List<(string? track,Border left,Border right)> meters=[];
    Histogram? histogram;

    void Panel(){
        Side.Children.Clear();meters.Clear();histogram=null;
        switch(side){
            case "color":ColorPanel();break;
            case "mixer":MixerPanel();break;
            default:InspectorPanel();break;
        }
    }
    // ── Building blocks ──
    TextBlock Label(string text,double size=12,string brush="TextSecondary",bool bold=false){
        var t=new TextBlock{Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
        t.SetResourceReference(TextBlock.ForegroundProperty,brush);t.SetResourceReference(TextBlock.FontFamilyProperty,"FontText");
        return t;
    }
    void Section(string title){
        var t=Label(title.ToUpperInvariant(),11,"TextTertiary",true);
        t.Margin=new Thickness(0,Side.Children.Count==0?0:16,0,6);
        Side.Children.Add(t);
    }
    void Empty(string text){var t=Label(text,13,"TextTertiary");t.Margin=new Thickness(0,8,0,0);Side.Children.Add(t);}
    // A labeled slider. history: one undo step per drag; throttle: apply at most every 150 ms while dragging
    // (color changes rebuild a LUT). Double-click the label to go back to the default.
    void Slider(string label,double value,double min,double max,Func<double,string> show,Action<double> set,double step=0,double reset=0,bool throttle=false){
        var row=new Grid{Height=32};
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(86)});
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(58)});
        var name=Label(label);
        Hint.SetText(name,"Double-click to reset");
        var bar=new Scrubber{Height=26,Value=(value-min)/(max-min),WheelStep=step>0?step/(max-min):0.02};
        bar.SetResourceReference(Scrubber.FillProperty,"Accent");
        var text=Label(show(value));text.HorizontalAlignment=HorizontalAlignment.Right;text.Typography.NumeralAlignment=FontNumeralAlignment.Tabular;
        Grid.SetColumn(bar,1);Grid.SetColumn(text,2);
        row.Children.Add(name);row.Children.Add(bar);row.Children.Add(text);
        bool pushed=false;long next=0;double pending=double.NaN;
        void Apply(double v){set(v);}
        bar.Moved+=(f,final)=>{
            double v=min+f*(max-min);
            if(step>0)v=Math.Round(v/step)*step;
            text.Text=show(v);
            if(!pushed){Editor.PushHistory();pushed=true;}
            dragging=!final;
            if(throttle&&!final&&Environment.TickCount64<next){pending=v;return;}
            next=Environment.TickCount64+150;pending=double.NaN;
            Apply(v);
            if(final)pushed=false;
        };
        name.MouseLeftButtonDown+=(_,e)=>{if(e.ClickCount==2){Editor.PushHistory();Apply(reset);bar.Value=(reset-min)/(max-min);text.Text=show(reset);}};
        Side.Children.Add(row);
    }
    void Toggle(string label,bool on,Action<bool> set){
        var row=new Grid{Height=32};
        row.Children.Add(Label(label));
        var b=new Button{Content=on?"On":"Off",HorizontalAlignment=HorizontalAlignment.Right,Height=26,Padding=new Thickness(14,0,14,0),MinWidth=56};
        b.SetResourceReference(StyleProperty,on?"AccentButton":"Standard");
        b.Click+=(_,_)=>{Editor.PushHistory();set(!on);Panel();};
        row.Children.Add(b);
        Side.Children.Add(row);
    }
    // A row that opens a menu of choices; the button shows the current one.
    void Choice(string label,string current,IEnumerable<(string text,Action act,bool on)> options){
        var row=new Grid{Height=34};
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(86)});
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(Label(label));
        var b=new Button{HorizontalAlignment=HorizontalAlignment.Stretch,Height=28,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,0,8,0)};
        b.SetResourceReference(StyleProperty,"Standard");
        var content=new Grid();
        var t=Label(current,12,"TextPrimary");t.TextWrapping=TextWrapping.NoWrap;t.TextTrimming=TextTrimming.CharacterEllipsis;t.Margin=new Thickness(0,0,16,0);
        var chevron=new TextBlock{Text="\uE70D",FontSize=9,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
        chevron.SetResourceReference(TextBlock.FontFamilyProperty,"FontIcons");chevron.SetResourceReference(TextBlock.ForegroundProperty,"TextTertiary");
        content.Children.Add(t);content.Children.Add(chevron);
        b.Content=content;
        b.Click+=(_,_)=>{
            var m=new Flyout();
            foreach(var (text,act,on) in options)m.Item(text,()=>{Editor.PushHistory();act();Panel();},on);
            m.Open(b,()=>{});
        };
        Grid.SetColumn(b,1);row.Children.Add(b);
        Side.Children.Add(row);
    }
    void Change(Clip c,Action<Clip> set)=>Editor.Update(c.Id,set);
    static string Pct(double v)=>$"{v*100:0}%";
    static string Sec(double v)=>v<0.005?"Off":$"{v:0.0} s";

    // ── Inspector ──
    void InspectorPanel(){
        var c=Editor.Primary;
        if(c==null){Empty("Select a clip on the timeline to change it.\n\nTip: Ctrl+K splits at the playhead, Shift+Del closes the gap.");return;}
        var head=Label(c.Type=="title"?"Title":c.Name,14,"TextPrimary",true);head.TextTrimming=TextTrimming.CharacterEllipsis;head.TextWrapping=TextWrapping.NoWrap;
        Side.Children.Add(head);
        double fps=Editor.Project.Fps>0?Editor.Project.Fps:30;
        var when=Label($"{Editor.Timecode(c.Start,fps)}  →  {Editor.Timecode(c.End,fps)}   ({c.Duration:0.00} s)",11,"TextTertiary");
        when.Margin=new Thickness(0,2,0,0);Side.Children.Add(when);
        if(c.Type=="title"&&c.Text is {} txt){
            Section("Text");
            var box=new TextBox{Text=txt.Content,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=56,Padding=new Thickness(8,6,8,6),
                Background=new SolidColorBrush(Color.FromArgb(0x14,255,255,255)),Foreground=Brushes.White,CaretBrush=Brushes.White,BorderThickness=new Thickness(1),
                BorderBrush=new SolidColorBrush(Color.FromArgb(0x24,255,255,255)),FontSize=13};
            bool typed=false;
            box.TextChanged+=(_,_)=>{if(!typed){Editor.PushHistory();typed=true;}Change(c,x=>x.Text!.Content=box.Text);};
            box.LostFocus+=(_,_)=>typed=false;
            Side.Children.Add(box);
            Choice("Font",txt.FontFamily,new[]{"Segoe UI","Arial","Georgia","Consolas","Impact"}.Select(f=>(f,(Action)(()=>Change(c,x=>x.Text!.FontFamily=f)),f==txt.FontFamily)));
            Slider("Size",txt.FontSize,12,200,v=>$"{v:0}",v=>Change(c,x=>x.Text!.FontSize=v),1,54);
            Choice("Color",Named(txt.Color),Swatches.Select(s=>(s.name,(Action)(()=>Change(c,x=>x.Text!.Color=s.hex)),s.hex.Equals(txt.Color,StringComparison.OrdinalIgnoreCase))));
            Choice("Align",Cap(txt.Align),new[]{"left","center","right"}.Select(a=>(Cap(a),(Action)(()=>Change(c,x=>x.Text!.Align=a)),a==txt.Align)));
            Toggle("Background",txt.BgEnabled,v=>Change(c,x=>x.Text!.BgEnabled=v));
            if(txt.BgEnabled){
                Choice("Box color",Named(txt.BgColor),Swatches.Select(s=>(s.name,(Action)(()=>Change(c,x=>x.Text!.BgColor=s.hex)),s.hex.Equals(txt.BgColor,StringComparison.OrdinalIgnoreCase))));
                Slider("Box opacity",txt.BgOpacity,0,1,Pct,v=>Change(c,x=>x.Text!.BgOpacity=v),0.01,0.72);
            }
        }
        if(c.Visual){
            Section("Picture");
            if(c.Type is "video" or "image"){
                var row=new Grid{Height=34};
                row.Children.Add(Label("Rotation"));
                var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
                var value=Label($"{c.Rotation}°",12,"TextPrimary");value.Margin=new Thickness(0,0,10,0);
                var left=new IconButton{Content="\uE7AD",Width=30,Height=28,FontSize=13,RenderTransformOrigin=new Point(.5,.5),RenderTransform=new ScaleTransform(-1,1)};
                var right=new IconButton{Content="\uE7AD",Width=30,Height=28,FontSize=13};
                Hint.SetText(left,"Rotate left 90°");Hint.SetText(right,"Rotate right 90°");
                left.Click+=(_,_)=>{Editor.PushHistory();Change(c,x=>x.Rotation=(x.Rotation+270)%360);Panel();};
                right.Click+=(_,_)=>{Editor.PushHistory();Change(c,x=>x.Rotation=(x.Rotation+90)%360);Panel();};
                buttons.Children.Add(value);buttons.Children.Add(left);buttons.Children.Add(right);
                row.Children.Add(buttons);
                Side.Children.Add(row);
            }
            Slider("Opacity",c.Opacity,0,1,Pct,v=>Change(c,x=>x.Opacity=v),0.01,1);
            if(c.Type!="title")Slider("Scale",c.Scale==0?1:c.Scale,0.1,4,Pct,v=>Change(c,x=>x.Scale=v),0.01,1);
            Slider("Position X",c.PosX,-100,100,v=>$"{v:0}%",v=>Change(c,x=>x.PosX=v),1,0);
            Slider("Position Y",c.PosY,-100,100,v=>$"{v:0}%",v=>Change(c,x=>x.PosY=v),1,c.Type=="title"?32:0);
        }
        Section("Timing");
        if(c.Type is "video" or "audio")Slider("Speed",c.Speed==0?1:c.Speed,0.25,4,v=>$"{v:0.##}×",v=>Change(c,x=>x.Speed=v),0.05,1);
        Slider("Fade in",c.FadeIn,0,5,Sec,v=>Change(c,x=>x.FadeIn=v),0.1,0);
        Slider("Fade out",c.FadeOut,0,5,Sec,v=>Change(c,x=>x.FadeOut=v),0.1,0);
        // A video's sound is its linked audio clip; show its level here too.
        var sound=c.Type=="audio"?c:c.LinkId!=null?Editor.Project.Clips.FirstOrDefault(o=>o.LinkId==c.LinkId&&o.Type=="audio"):null;
        if(sound!=null){
            Section("Sound");
            Slider("Gain",sound.GainDb,-30,12,v=>$"{v:+0.0;−0.0;0} dB",v=>Change(sound,x=>x.GainDb=v),0.5,0);
            Toggle("Mute clip",sound.Muted,v=>Change(sound,x=>x.Muted=v));
        }
    }
    static string Cap(string s)=>s==""?s:char.ToUpperInvariant(s[0])+s[1..];
    static readonly (string name,string hex)[] Swatches=[("White","#ffffff"),("Black","#000000"),("Graphite","#0f172a"),("Warm yellow","#ffd166"),
        ("Signal red","#ef4444"),("Sky blue","#60a5fa"),("Violet","#a78bfa"),("Sand","#e7d3b1")];
    static string Named(string hex)=>Swatches.FirstOrDefault(s=>s.hex.Equals(hex,StringComparison.OrdinalIgnoreCase)).name??hex;

    // ── Color (CutLite's grade.js: Space, Light, Balance, LUT) ──
    void ColorPanel(){
        var c=Editor.Primary;
        if(c==null||c.Type is not ("video" or "image")){Empty("Select a video or photo clip to adjust its color.");return;}
        var top=new Grid{Margin=new Thickness(0,0,0,4)};
        var head=Label(c.Name,14,"TextPrimary",true);head.TextTrimming=TextTrimming.CharacterEllipsis;head.TextWrapping=TextWrapping.NoWrap;head.Margin=new Thickness(0,0,90,0);
        top.Children.Add(head);
        var original=new Button{Content="Original",HorizontalAlignment=HorizontalAlignment.Right,Height=26,Padding=new Thickness(12,0,12,0)};
        original.SetResourceReference(StyleProperty,Playback.Bypass==c.Id?"AccentButton":"Standard");
        Hint.SetText(original,"Compare with the ungraded clip (monitor only)");
        original.Click+=(_,_)=>{Playback.Bypass=Playback.Bypass==c.Id?null:c.Id;Editor.Emit("project");Panel();};
        top.Children.Add(original);
        Side.Children.Add(top);

        Section("Input color space");
        var profile=c.Conversion??"";
        Choice("Camera",Grade.Profiles.First(p=>p.id==profile).label,Grade.Profiles.Select(p=>(p.label,(Action)(()=>Change(c,x=>x.Conversion=p.id==""?null:p.id)),p.id==profile)));
        var g=c.Grade??new GradeSettings();
        Choice("Highlights",g.Filmic?"Filmic roll-off":"Standard",[
            ("Standard",()=>Grade_(c,x=>x.Filmic=false),!g.Filmic),
            ("Filmic roll-off (Frameway)",()=>Grade_(c,x=>x.Filmic=true),g.Filmic)]);
        var hint=Label("Pick the camera's log profile. If your LUT already converts log footage, leave this on Rec. 709.",11,"TextTertiary");
        hint.Margin=new Thickness(0,2,0,0);Side.Children.Add(hint);

        Section("Light");
        foreach(var (key,label,limit,step) in Grade.Light)GradeSlider(c,key,label,limit,step);
        Section("Balance");
        foreach(var (key,label,limit,step) in Grade.Balance)GradeSlider(c,key,label,limit,step);

        Section("Look LUT");
        var luts=(Luts?.Invoke()??[]).Where(File.Exists).ToList();
        if(c.Lut is {} cur&&File.Exists(cur)&&!luts.Contains(cur,StringComparer.OrdinalIgnoreCase))luts.Insert(0,cur);
        var options=new List<(string,Action,bool)>{("None",()=>Change(c,x=>x.Lut=null),c.Lut==null)};
        foreach(var l in luts)options.Add((Path.GetFileNameWithoutExtension(l),()=>Change(c,x=>x.Lut=l),l.Equals(c.Lut,StringComparison.OrdinalIgnoreCase)));
        options.Add(("Load .cube LUT…",()=>{
            using var d=new System.Windows.Forms.OpenFileDialog{Filter="3D LUT|*.cube"};
            if(Ask?.Invoke(d)==true)Change(c,x=>x.Lut=d.FileName);
        },false));
        Choice("LUT",c.Lut is {} lp?Path.GetFileNameWithoutExtension(lp):"None",options);

        Section("RGB histogram");
        histogram=new Histogram{Height=84,Margin=new Thickness(0,2,0,0)};
        Side.Children.Add(histogram);
        var reset=new Button{Content="Reset all color settings",Margin=new Thickness(0,14,0,0),Height=30,HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(14,0,14,0)};
        reset.SetResourceReference(StyleProperty,"Standard");
        reset.Click+=(_,_)=>{Editor.PushHistory();Change(c,x=>{x.Grade=null;x.Conversion=null;x.Lut=null;});Panel();};
        Side.Children.Add(reset);
    }
    void Grade_(Clip c,Action<GradeSettings> set)=>Change(c,x=>{x.Grade??=new GradeSettings();set(x.Grade);if(x.Grade.Empty)x.Grade=null;});
    void GradeSlider(Clip c,string key,string label,double limit,double step){
        var prop=typeof(GradeSettings).GetProperty(char.ToUpperInvariant(key[0])+key[1..])!;
        double value=c.Grade==null?0:(double)prop.GetValue(c.Grade)!;
        Func<double,string> show=key=="exposure"?v=>$"{v:+0.0;−0.0;0} EV":key=="hue"?v=>$"{v:+0;−0;0}°":v=>$"{v:+0;−0;0}";
        Slider(label,value,-limit,limit,show,v=>Grade_(c,x=>prop.SetValue(x,v)),step,0,throttle:true);
    }

    // ── Mixer ──
    void MixerPanel(){
        foreach(var t in Editor.Project.Tracks.Where(t=>t.Type=="audio")){
            Section(t.Name);
            Slider("Volume",t.VolumeDb,-60,12,v=>v<=-59.5?"−∞":$"{v:+0.0;−0.0;0} dB",v=>Editor.UpdateTrack(t.Id,x=>x.VolumeDb=v),0.5,0);
            Slider("Pan",t.Pan,-1,1,v=>Math.Abs(v)<0.01?"Center":v<0?$"L {-v*100:0}":$"R {v*100:0}",v=>Editor.UpdateTrack(t.Id,x=>x.Pan=v),0.02,0);
            var row=new Grid{Height=30};
            var switches=new StackPanel{Orientation=Orientation.Horizontal};
            switches.Children.Add(Switch("M",t.Muted,"Mute",()=>Editor.UpdateTrack(t.Id,x=>x.Muted=!x.Muted),text:true));
            switches.Children.Add(Switch("S",t.Solo,"Solo",()=>Editor.UpdateTrack(t.Id,x=>x.Solo=!x.Solo),text:true));
            row.Children.Add(switches);
            row.Children.Add(Meter(t.Id));
            Side.Children.Add(row);
        }
        Section("Master");
        var p=Editor.Project;
        Slider("Volume",p.MasterVolumeDb,-60,12,v=>v<=-59.5?"−∞":$"{v:+0.0;−0.0;0} dB",v=>{p.MasterVolumeDb=v;Editor.Emit("tracks");},0.5,0);
        var master=new Grid{Height=30};
        var mute=Switch("M",p.MasterMuted,"Mute everything",()=>{Editor.PushHistory();p.MasterMuted=!p.MasterMuted;Editor.Emit("tracks");},text:true);
        mute.HorizontalAlignment=HorizontalAlignment.Left;
        master.Children.Add(mute);
        master.Children.Add(Meter(null));
        Side.Children.Add(master);
    }
    // Two thin bars (left, right) that follow the mixer's peaks while playing.
    FrameworkElement Meter(string? track){
        var stack=new StackPanel{Width=150,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
        Border Bar(){
            var rail=new Border{Height=4,Margin=new Thickness(0,1,0,1),CornerRadius=new CornerRadius(2),Background=new SolidColorBrush(Color.FromArgb(0x1E,255,255,255))};
            var fill=new Border{Height=4,Width=0,HorizontalAlignment=HorizontalAlignment.Left,CornerRadius=new CornerRadius(2)};
            fill.SetResourceReference(Border.BackgroundProperty,"Accent");
            rail.Child=fill;stack.Children.Add(rail);return fill;
        }
        var l=Bar();var r=Bar();
        meters.Add((track,l,r));
        return stack;
    }
    void Meters(){
        foreach(var (track,l,r) in meters){
            var (pl,pr)=Playback.Audio.TakePeak(track);
            // dBFS from -48 to 0 across the bar; falls back smoothly between peaks.
            static double W(float peak)=>peak<=0?0:Math.Clamp((20*Math.Log10(peak)+48)/48,0,1)*150;
            l.Width=Math.Max(W(pl),l.Width*0.85);r.Width=Math.Max(W(pr),r.Width*0.85);
        }
        if(histogram!=null&&Environment.TickCount64>=nextHistogram){nextHistogram=Environment.TickCount64+250;histogram.Show(Screen.Shown);}
    }
    long nextHistogram;

    // ── Export ──
    bool exporting;
    CancellationTokenSource? exportStop;
    static string exportFolder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"Frameway");
    void ShowExport(){
        if(Editor.Project.Clips.Count==0){Note("Add clips to the timeline first");return;}
        Playback.Pause();
        var p=Editor.Project;
        var o=new ExportOptions{Width=p.Width,Height=p.Height,Fps=p.Fps,Crf=18,Preset="fast"};
        ExportCard.Children.Clear();
        var title=Label("Export MP4",20,"TextPrimary",true);title.SetResourceReference(TextBlock.FontFamilyProperty,"FontDisplay");
        ExportCard.Children.Add(title);
        var sub=Label($"H.264 video and AAC sound, {Editor.TotalDuration:0.0} s",12,"TextTertiary");sub.Margin=new Thickness(0,2,0,12);
        ExportCard.Children.Add(sub);
        var name=new TextBox{Text=string.Concat(p.Name.Split(Path.GetInvalidFileNameChars()))+".mp4",Height=30,Padding=new Thickness(8,5,8,5),FontSize=13,
            Background=new SolidColorBrush(Color.FromArgb(0x14,255,255,255)),Foreground=Brushes.White,CaretBrush=Brushes.White,
            BorderBrush=new SolidColorBrush(Color.FromArgb(0x24,255,255,255))};
        ExportCard.Children.Add(Field("File name",name));
        var folder=Label(exportFolder,12,"TextPrimary");folder.TextTrimming=TextTrimming.CharacterEllipsis;folder.TextWrapping=TextWrapping.NoWrap;
        var browse=new Button{Content="Browse…",Height=28,Padding=new Thickness(12,0,12,0),Margin=new Thickness(8,0,0,0)};browse.SetResourceReference(StyleProperty,"Standard");
        browse.Click+=(_,_)=>{
            using var d=new System.Windows.Forms.FolderBrowserDialog{SelectedPath=Directory.Exists(exportFolder)?exportFolder:""};
            if(Ask?.Invoke(d)==true){exportFolder=d.SelectedPath;folder.Text=exportFolder;}
        };
        var where=new DockPanel();DockPanel.SetDock(browse,Dock.Right);where.Children.Add(browse);where.Children.Add(folder);
        ExportCard.Children.Add(Field("Save to",where));
        ExportCard.Children.Add(Field("Size",Picker(new[]{($"Sequence  {p.Width} × {p.Height}",p.Width,p.Height),("4K  3840 × 2160",3840,2160),("1440p  2560 × 1440",2560,1440),
            ("1080p  1920 × 1080",1920,1080),("720p  1280 × 720",1280,720)}.Select(s=>(s.Item1,(Action)(()=>{o.Width=s.Item2;o.Height=s.Item3;}))).ToList())));
        ExportCard.Children.Add(Field("Frame rate",Picker(new[]{p.Fps,24,25,30,60}.Distinct().Select(f=>($"{Fps(f)} fps"+(f==p.Fps?"  (sequence)":""),(Action)(()=>o.Fps=f))).ToList())));
        ExportCard.Children.Add(Field("Quality",Picker([("Balanced  (CRF 18, fast)",()=>{o.Crf=18;o.Preset="fast";}),("High  (CRF 16, slower)",()=>{o.Crf=16;o.Preset="medium";}),
            ("Compact  (CRF 23, quick)",()=>{o.Crf=23;o.Preset="veryfast";})])));
        var rail=new Border{Height=6,CornerRadius=new CornerRadius(3),Margin=new Thickness(0,16,0,6),Background=new SolidColorBrush(Color.FromArgb(0x1E,255,255,255)),Visibility=Visibility.Collapsed};
        var fill=new Border{Width=0,HorizontalAlignment=HorizontalAlignment.Left,CornerRadius=new CornerRadius(3)};fill.SetResourceReference(Border.BackgroundProperty,"Accent");
        rail.Child=fill;ExportCard.Children.Add(rail);
        var status=Label("",12,"TextSecondary");ExportCard.Children.Add(status);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,18,0,0)};
        var close=new Button{Content="Cancel",Height=32,MinWidth=96,Margin=new Thickness(0,0,8,0)};close.SetResourceReference(StyleProperty,"Standard");
        var render=new Button{Content="Render MP4",Height=32,MinWidth=120};render.SetResourceReference(StyleProperty,"AccentButton");
        buttons.Children.Add(close);buttons.Children.Add(render);ExportCard.Children.Add(buttons);
        close.Click+=(_,_)=>{if(exporting)exportStop?.Cancel();else HideExport();};
        render.Click+=async(_,_)=>{
            var file=name.Text.Trim();
            if(file=="")return;
            if(!file.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))file+=".mp4";
            try{Directory.CreateDirectory(exportFolder);}catch(Exception ex){status.Text="Can't use that folder: "+ex.Message;return;}
            o.OutputPath=Path.Combine(exportFolder,file);
            exporting=true;exportStop=new();render.IsEnabled=false;close.Content="Stop";
            rail.Visibility=Visibility.Visible;status.Text="Rendering…";
            var watch=Stopwatch.StartNew();
            string? error;
            try{
                error=await Exporter.Run(Editor.Project,o,pct=>Dispatcher.Invoke(()=>{
                    fill.Width=rail.ActualWidth*pct/100;
                    double left=pct>2?watch.Elapsed.TotalSeconds*(100-pct)/pct:0;
                    status.Text=pct>=100?"Finishing…":$"Rendering  {pct}%"+(left>1?$"  ·  about {(left>=60?$"{left/60:0} min":$"{left:0} s")} left":"");
                }),exportStop.Token);
            }catch(OperationCanceledException){error="Stopped";}
            exporting=false;render.IsEnabled=true;close.Content="Close";
            if(error==null){
                status.Text=$"Saved {file} in {watch.Elapsed.TotalSeconds:0} s.";
                render.Content="Show in folder";
                render.Click+=(_,_)=>Process.Start(new ProcessStartInfo("explorer.exe",$"/select,\"{o.OutputPath}\""){UseShellExecute=true});
            }else{
                fill.Width=0;
                status.Text=error=="Stopped"?"Export stopped.":"Export failed: "+error.Split('\n').Last().Trim();
                try{if(File.Exists(o.OutputPath)&&error=="Stopped")File.Delete(o.OutputPath);}catch{}
            }
        };
        ExportLayer.Visibility=Visibility.Visible;
    }
    void HideExport(){ExportLayer.Visibility=Visibility.Collapsed;Focus();}
    FrameworkElement Field(string label,FrameworkElement control){
        var row=new Grid{Margin=new Thickness(0,0,0,10)};
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(96)});
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(Label(label));
        Grid.SetColumn(control,1);row.Children.Add(control);
        return row;
    }
    // A button showing the chosen option; the first is chosen to start with.
    FrameworkElement Picker(List<(string text,Action act)> options){
        var b=new Button{Height=30,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,0,10,0)};
        b.SetResourceReference(StyleProperty,"Standard");
        int chosen=0;
        void Show(){b.Content=options[chosen].text+"   ▾";}
        Show();
        b.Click+=(_,_)=>{
            var m=new Flyout();
            for(int i=0;i<options.Count;i++){int k=i;m.Item(options[k].text,()=>{chosen=k;options[k].act();Show();},k==chosen);}
            m.Open(b,()=>{});
        };
        return b;
    }
}

// Red, green and blue distributions of the frame in the monitor (CutLite's scope), drawn as soft areas.
sealed class Histogram:FrameworkElement {
    readonly int[][] bins=[new int[64],new int[64],new int[64]];
    bool has;
    static readonly Brush[] Fill=[Make(0xFF,0x5A,0x5A),Make(0x5A,0xE0,0x8C),Make(0x5A,0x9C,0xFF)];
    static Brush Make(byte r,byte g,byte b){var s=new SolidColorBrush(Color.FromArgb(0x70,r,g,b));s.Freeze();return s;}
    public void Show((byte[] pixels,int width,int height)? frame){
        if(frame is not var (px,w,h)){if(has){has=false;InvalidateVisual();}return;}
        foreach(var b in bins)Array.Clear(b);
        int step=Math.Max(1,w*h/40000)*4;
        for(int i=0;i+3<px.Length;i+=step){bins[2][px[i]>>2]++;bins[1][px[i+1]>>2]++;bins[0][px[i+2]>>2]++;}
        has=true;InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc){
        var back=new SolidColorBrush(Color.FromArgb(0x14,255,255,255));
        dc.DrawRoundedRectangle(back,null,new Rect(RenderSize),4,4);
        if(!has||ActualWidth<2)return;
        double max=bins.Max(b=>b.Max());if(max<=0)return;
        for(int ch=0;ch<3;ch++){
            var g=new StreamGeometry();
            using(var c=g.Open()){
                c.BeginFigure(new Point(0,ActualHeight),true,true);
                for(int i=0;i<64;i++)c.LineTo(new Point(i*(ActualWidth/63),ActualHeight-Math.Sqrt(bins[ch][i]/max)*(ActualHeight-4)),true,false);
                c.LineTo(new Point(ActualWidth,ActualHeight),true,false);
            }
            g.Freeze();dc.DrawGeometry(Fill[ch],null,g);
        }
    }
}
