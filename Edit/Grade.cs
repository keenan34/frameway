using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Frameway.Edit;

// CutLite's color pipeline (lib/color.js and lib/luts.js): camera encodings are decoded to linear light,
// converted to Rec.709 primaries (D65), given the primary correction, encoded back to Rec.709 (or
// Frameway's filmic roll-off), then the hue/saturation turn about the luma axis. Everything is baked
// into one 33³ LUT so the preview (FFmpeg lut3d per frame window) and the export match exactly.
static class Grade {
    public static readonly (string id,string label)[] Profiles=[
        ("","Rec. 709 / No conversion"),
        ("vlog709","Panasonic V-Log / V-Gamut"),
        ("slog3cine709","Sony S-Log3 / S-Gamut3.Cine"),
        ("slog3709","Sony S-Log3 / S-Gamut3"),
        ("apple709","Apple Log / Rec. 2020"),
        ("logc3709","ARRI LogC3 / Wide Gamut 3 (EI 800)"),
        ("rec2020709","Rec. 2020 SDR"),
        ("srgb709","sRGB")];
    public static readonly (string key,string label,double limit,double step)[] Light=[
        ("exposure","Exposure",4,0.1),("contrast","Contrast",100,1),("highlights","Highlights",100,1),("shadows","Shadows",100,1)];
    public static readonly (string key,string label,double limit,double step)[] Balance=[
        ("temperature","Warmth",100,1),("tint","Tint",100,1),("saturation","Saturation",100,1),("hue","Hue",180,1),
        ("red","Red",100,1),("green","Green",100,1),("blue","Blue",100,1)];

    static double Clamp(double v)=>Math.Min(1,Math.Max(0,v));
    static double Decode709(double x)=>x<0.081?x/4.5:Math.Pow((x+0.099)/1.099,1/0.45);
    static double Encode709(double x)=>x<0.018?4.5*x:1.099*Math.Pow(x,0.45)-0.099;
    static double Slog(double x)=>x*1023<171.2102946929?(x*1023-95)*0.01125/(171.2102946929-95):0.19*Math.Pow(10,(x*1023-420)/261.5)-0.01;
    static double LogC(double x)=>x>0.149658?(Math.Pow(10,(x-0.385537)/0.247190)-0.052272)/5.555556:(x-0.092809)/5.367655;
    static double Apple(double x)=>x<47.28711236*Math.Pow(0.01+0.05641088,2)?Math.Sqrt(x/47.28711236)-0.05641088:Math.Pow(2,(x-0.69336945)/0.08550479)-0.00964052;
    static double Vlog(double x)=>x<0.181?(x-0.125)/5.6:Math.Pow(10,(x-0.598206)/0.241514)-0.00873;
    static double Srgb(double x)=>x<=0.04045?x/12.92:Math.Pow((x+0.055)/1.055,2.4);
    // JS's ** with a negative base and fractional exponent is NaN, like Math.Pow; keep that behavior.

    static double[] FromXYZ(double[] m){
        double[] xyz709=[3.24096994,-1.53738318,-0.49861076,-0.96924364,1.87596750,0.04155506,0.05563008,-0.20397696,1.05697151];
        var r=new double[9];
        for(int i=0;i<9;i++){int j=i-i%3,k=i%3;r[i]=xyz709[j]*m[k]+xyz709[j+1]*m[k+3]+xyz709[j+2]*m[k+6];}
        return r;
    }
    static readonly double[] Identity=[1,0,0,0,1,0,0,0,1];
    static readonly double[] Bt2020=[1.660491,-0.587641,-0.07285,-0.12455,1.1329,-0.00835,-0.018151,-0.100579,1.11873];
    static readonly Dictionary<string,(Func<double,double> decode,double[] m)> Table=new(){
        ["rec709"]=(Decode709,Identity),
        ["srgb709"]=(Srgb,Identity),
        ["rec2020709"]=(Decode709,Bt2020),
        ["apple709"]=(Apple,Bt2020),
        ["vlog709"]=(Vlog,[1.806576,-0.695697,-0.110879,-0.170090,1.305955,-0.135865,-0.025206,-0.154468,1.179674]),
        ["slog3cine709"]=(Slog,FromXYZ([0.5990839208,0.2489255161,0.1024464902,0.2150758201,0.8850685017,-0.1001443219,-0.0320658495,-0.0276583907,1.1487819910])),
        ["slog3709"]=(Slog,FromXYZ([0.7064827132,0.1288010498,0.1151721641,0.2709796708,0.7866064112,-0.057586082,-0.0096778454,0.0046000375,1.0941355587])),
        ["logc3709"]=(LogC,FromXYZ([0.638008,0.214704,0.097744,0.291954,0.823841,-0.115795,0.002798,-0.067034,1.153294])),
    };
    static double Filmic(double v){
        double x=Math.Max(0,v)*0.6;
        return Math.Pow(Clamp(x*(2.51*x+0.03)/(x*(2.43*x+0.59)+0.14)),1/2.4);
    }
    // normalizeGrade: clamp each control to its range; zeros and non-numbers drop out.
    public static GradeSettings Normalize(GradeSettings? raw){
        var g=new GradeSettings();
        if(raw==null)return g;
        static double L(double v,double limit)=>double.IsFinite(v)?Math.Max(-limit,Math.Min(limit,v)):0;
        g.Exposure=L(raw.Exposure,4);g.Contrast=L(raw.Contrast,100);g.Highlights=L(raw.Highlights,100);g.Shadows=L(raw.Shadows,100);
        g.Temperature=L(raw.Temperature,100);g.Tint=L(raw.Tint,100);g.Saturation=L(raw.Saturation,100);g.Hue=L(raw.Hue,180);
        g.Red=L(raw.Red,100);g.Green=L(raw.Green,100);g.Blue=L(raw.Blue,100);g.Filmic=raw.Filmic;
        return g;
    }
    public delegate void Transform(double r,double g,double b,Span<double> output);
    public static Transform Correction(string profile,GradeSettings? raw){
        if(!Table.TryGetValue(profile,out var p))throw new ArgumentException("Unknown input color space.");
        var (decode,m)=p;
        var grade=Normalize(raw);
        Func<double,double> output=grade.Filmic?Filmic:Encode709;
        double ev=grade.Exposure;
        double warm=grade.Temperature/100*0.65,magenta=grade.Tint/100*0.45;
        double gainR=Math.Pow(2,ev+warm+magenta/2+grade.Red/100);
        double gainG=Math.Pow(2,ev-magenta+grade.Green/100);
        double gainB=Math.Pow(2,ev-warm+magenta/2+grade.Blue/100);
        double contrast=1+grade.Contrast/100,sat=1+grade.Saturation/100;
        double rad=grade.Hue*Math.PI/180,cos=sat*Math.Cos(rad),sin=sat*Math.Sin(rad);
        double low=grade.Shadows/100*0.24,high=grade.Highlights/100*0.24;
        double Tone(double v){
            double q=(output(v)-0.41)*contrast+0.41,c=Clamp(q);
            return q+low*Math.Pow(1-c,3)+high*Math.Pow(c,3);
        }
        return (r,g,b,o)=>{
            double x=decode(r),y=decode(g),z=decode(b);
            double R=Tone((m[0]*x+m[1]*y+m[2]*z)*gainR);
            double G=Tone((m[3]*x+m[4]*y+m[5]*z)*gainG);
            double B=Tone((m[6]*x+m[7]*y+m[8]*z)*gainB);
            // Rotate the Rec.709 chroma pair about the luma axis.
            double Y=0.2126*R+0.7152*G+0.0722*B;
            double u=(B-Y)/1.8556,v=(R-Y)/1.5748;
            double red=Y+1.5748*(v*cos+u*sin),blue=Y+1.8556*(u*cos-v*sin);
            o[0]=Clamp(red);o[1]=Clamp((Y-0.2126*red-0.0722*blue)/0.7152);o[2]=Clamp(blue);
        };
    }
    static readonly string Folder=Path.Combine(Media.Root,"Grades");
    // The grade as LUT files for FFmpeg's lut3d, in the order they apply: the baked conversion and
    // correction, then the clip's own .cube look. Paths are relative to Media.Root, which FFmpeg runs
    // in, because filter arguments can't hold a drive letter's colon.
    public static List<string> Files(Clip clip){
        var files=new List<string>();
        var grade=Normalize(clip.Grade);
        string conversion=clip.Conversion??"";
        if(conversion!=""||!grade.Empty){
            var profile=conversion==""?"rec709":conversion;
            var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new object[]{profile,grade},Editor.Json)))).ToLowerInvariant();
            var file=Path.Combine(Folder,"v1-"+key[..32]+".cube");
            if(!File.Exists(file)){
                Directory.CreateDirectory(Folder);
                var t=Correction(profile,grade);
                const int n=33;
                var part=file+".part";
                Cube.Write(part,n,[0,0,0],[1,1,1],(r,g,b,o)=>t(r/(n-1d),g/(n-1d),b/(n-1d),o));
                File.Move(part,file,true);
                Trim();
            }
            files.Add(file);
        }
        if(clip.Lut is {} lut&&File.Exists(lut)){
            // A copy under Media.Root, named by content, so the relative path works and edits to the original show up.
            var key=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(lut))).ToLowerInvariant();
            var copy=Path.Combine(Folder,"look-"+key[..32]+".cube");
            if(!File.Exists(copy)){Directory.CreateDirectory(Folder);File.Copy(lut,copy,true);}
            files.Add(copy);
        }
        return files;
    }
    // The clip's whole grade as ONE LUT (the conversion/correction table with the look sampled on top),
    // for GPU processing, which applies a single LUT. Null when the clip isn't graded.
    public static string? Combined(Clip clip){
        var files=Files(clip);
        if(files.Count==0)return null;
        if(files.Count==1)return files[0];
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|",files)))).ToLowerInvariant();
        var file=Path.Combine(Folder,"both-"+key[..32]+".cube");
        if(File.Exists(file))return file;
        var a=Cube.Load(files[0]);var b=Cube.Load(files[1]);
        if(a==null||b==null)return files[0];
        int n=a.Size;
        var part=file+".part";
        Cube.Write(part,n,a.Min,a.Max,(r,g,bl,o)=>{
            int i=r+g*n+bl*n*n;
            b.Sample(a.Rgb[i*3],a.Rgb[i*3+1],a.Rgb[i*3+2],o);
        });
        File.Move(part,file,true);
        return file;
    }
    public static string Relative(string file)=>Path.GetRelativePath(Media.Root,file).Replace(Path.DirectorySeparatorChar,'/');
    public static IEnumerable<string> Filters(Clip clip)=>
        Files(clip).Select(f=>"lut3d=file="+Path.GetRelativePath(Media.Root,f).Replace('\\','/')+":interp=trilinear");
    public static bool Graded(Clip clip)=>!string.IsNullOrEmpty(clip.Conversion)||!Normalize(clip.Grade).Empty||clip.Lut is {} l&&File.Exists(l);
    // Old tables can always be rebuilt from the project; keep the folder from growing without end.
    static void Trim(){
        try{
            var tables=new DirectoryInfo(Folder).GetFiles("v1-*.cube");
            if(tables.Length<=64)return;
            foreach(var f in tables)if(DateTime.UtcNow-f.LastWriteTimeUtc>TimeSpan.FromDays(1))f.Delete();
        }catch{}
    }
}
