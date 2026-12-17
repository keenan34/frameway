using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;
using Application=System.Windows.Application;
using Color=System.Windows.Media.Color;
namespace Frameway.UI;

// App-wide WPF resources: the Fluent theme, the Windows accent color and the glass tint.
static class Fluent {
    public static Color Accent{get;private set;}=Color.FromRgb(0x60,0xCD,0xFF);
    public static event Action? AccentChanged;
    public static void Start(){
        var app=Application.Current??new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Frameway;component/UI/Theme.xaml",UriKind.Absolute)});
        LoadAccent();
        SystemEvents.UserPreferenceChanged+=(_,e)=>{
            if(e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                app.Dispatcher.BeginInvoke(()=>{LoadAccent();AccentChanged?.Invoke();});
        };
    }
    // Dark mode accent fills use the palette's "Light 2" shade, the second entry of AccentPalette.
    // Dark accents (slate, graphite) are lifted toward white until they stand out from the glass,
    // and the glyph on top flips between black and white for whichever reads better.
    static void LoadAccent(){
        try{
            using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            if(key?.GetValue("AccentPalette") is byte[] p&&p.Length>=8)Accent=Color.FromRgb(p[4],p[5],p[6]);
        }catch{}
        var surface=Color.FromRgb(0x20,0x20,0x20);
        for(int i=0;i<12&&Contrast(Accent,surface)<4.5;i++)Accent=Mix(Accent,Colors.White,.15);
        Put("Accent",Accent);
        Put("OnAccent",Contrast(Accent,Colors.Black)>=Contrast(Accent,Colors.White)?Color.FromArgb(0xE6,0,0,0):Colors.White);
    }
    static Color Mix(Color a,Color b,double t)=>Color.FromRgb((byte)(a.R+(b.R-a.R)*t),(byte)(a.G+(b.G-a.G)*t),(byte)(a.B+(b.B-a.B)*t));
    static double Luminance(Color c){
        static double L(byte v){double s=v/255d;return s<=.03928?s/12.92:Math.Pow((s+.055)/1.055,2.4);}
        return .2126*L(c.R)+.7152*L(c.G)+.0722*L(c.B);
    }
    static double Contrast(Color a,Color b){double x=Luminance(a),y=Luminance(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);}
    // With blur the tint can stay light; without it the controls need more body to read over video.
    public static void Glass(bool blur)=>Put("GlassTint",Color.FromArgb(blur?(byte)0xBD:(byte)0xEB,0x1C,0x1C,0x1C));
    static void Put(string key,Color c){
        var brush=new SolidColorBrush(c);brush.Freeze();
        Application.Current.Resources[key]=brush;
    }
}
