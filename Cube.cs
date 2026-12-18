using System.Globalization;
using System.Text;

namespace Frameway;

// A 3D .cube LUT in memory: red changes fastest, values per grid point in Rgb (r,g,b,r,g,b…).
// Shared by the player's color layers and the editor's grades, which bake everything into one LUT
// so mpv (preview) and FFmpeg's lut3d (export) each do a single trilinear lookup per pixel.
sealed class Cube {
    public readonly int Size;
    public readonly double[] Min,Max;
    public readonly float[] Rgb;
    Cube(int size,double[] min,double[] max,float[] rgb){Size=size;Min=min;Max=max;Rgb=rgb;}

    static readonly Dictionary<string,(long stamp,Cube? cube)> cache=new(StringComparer.OrdinalIgnoreCase);
    // Cached by path and modified time. 1D LUTs and broken files come back null.
    public static Cube? Load(string path){
        long stamp=File.GetLastWriteTimeUtc(path).Ticks;
        lock(cache){
            if(cache.TryGetValue(path,out var hit)&&hit.stamp==stamp)return hit.cube;
            var cube=Read(path);
            cache[path]=(stamp,cube);
            return cube;
        }
    }
    static Cube? Read(string path){
        int size=0;double[] min=[0,0,0],max=[1,1,1];var rgb=new List<float>();
        foreach(var raw in File.ReadLines(path)){
            var line=raw.Trim();
            if(line==""||line[0]=='#'||line.StartsWith("TITLE"))continue;
            var p=line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(p[0]=="LUT_1D_SIZE")return null;
            if(p[0]=="LUT_3D_SIZE"){size=int.Parse(p[1],CultureInfo.InvariantCulture);continue;}
            if(p[0]=="DOMAIN_MIN"){min=p[1..4].Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray();continue;}
            if(p[0]=="DOMAIN_MAX"){max=p[1..4].Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray();continue;}
            if(p.Length<3||char.IsLetter(p[0][0]))continue;
            for(int i=0;i<3;i++)rgb.Add(float.Parse(p[i],CultureInfo.InvariantCulture));
        }
        return size>1&&rgb.Count==size*size*size*3?new Cube(size,min,max,rgb.ToArray()):null;
    }
    // The input value of grid index i (0..Size-1) on channel ch.
    public double At(int i,int ch)=>Min[ch]+(Max[ch]-Min[ch])*i/(Size-1);
    // Trilinear lookup of one input color, the way mpv and FFmpeg's lut3d interpolate.
    public void Sample(double r,double g,double b,Span<double> output){
        int n=Size;
        Span<double> u=stackalloc double[3];
        Span<int> lo=stackalloc int[3],hi=stackalloc int[3];
        double[] at=[r,g,b];
        for(int ch=0;ch<3;ch++){
            double x=Math.Clamp((at[ch]-Min[ch])/(Max[ch]-Min[ch])*(n-1),0,n-1);
            lo[ch]=(int)x;hi[ch]=Math.Min(lo[ch]+1,n-1);u[ch]=x-lo[ch];
        }
        for(int ch=0;ch<3;ch++){
            double sum=0;
            for(int corner=0;corner<8;corner++){
                int ri=(corner&1)!=0?hi[0]:lo[0],gi=(corner&2)!=0?hi[1]:lo[1],bi=(corner&4)!=0?hi[2]:lo[2];
                double w=((corner&1)!=0?u[0]:1-u[0])*((corner&2)!=0?u[1]:1-u[1])*((corner&4)!=0?u[2]:1-u[2]);
                if(w>0)sum+=w*Rgb[(ri+gi*n+bi*n*n)*3+ch];
            }
            output[ch]=sum;
        }
    }
    // Writes an n³ LUT: point(r,g,b,output) fills the output color for grid indices r, g, b.
    public delegate void Point(int r,int g,int b,Span<double> output);
    public static void Write(string file,int n,double[] min,double[] max,Point point){
        var text=new StringBuilder(n*n*n*28);
        text.Append("LUT_3D_SIZE ").Append(n).Append('\n');
        text.Append(FormattableString.Invariant($"DOMAIN_MIN {min[0]} {min[1]} {min[2]}\nDOMAIN_MAX {max[0]} {max[1]} {max[2]}\n"));
        Span<double> o=stackalloc double[3];
        for(int b=0;b<n;b++)for(int g=0;g<n;g++)for(int r=0;r<n;r++){
            point(r,g,b,o);
            for(int ch=0;ch<3;ch++)text.Append(o[ch].ToString("0.######",CultureInfo.InvariantCulture)).Append(ch<2?' ':'\n');
        }
        File.WriteAllText(file,text.ToString());
    }
}
