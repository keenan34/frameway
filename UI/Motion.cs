using System.Windows;
using System.Windows.Media.Animation;
namespace Frameway.UI;

// Fluent motion: things arrive fast and settle softly, leave quickly and get out of the way.
static class Motion {
    public static readonly Duration Hover=new(TimeSpan.FromMilliseconds(83));
    public static readonly Duration Exit=new(TimeSpan.FromMilliseconds(167));
    public static readonly Duration Enter=new(TimeSpan.FromMilliseconds(250));
    public static readonly Duration Unfold=new(TimeSpan.FromMilliseconds(333));
    public static readonly IEasingFunction Decelerate=Make(0,0,0,1);
    public static readonly IEasingFunction Accelerate=Make(1,0,1,1);
    public static readonly IEasingFunction Point=Make(.55,.55,0,1);

    static IEasingFunction Make(double a,double b,double c,double d){var e=new Bezier(a,b,c,d);e.Freeze();return e;}
    // CSS-style cubic-bezier(x1,y1,x2,y2) easing.
    sealed class Bezier:EasingFunctionBase {
        readonly double x1,y1,x2,y2;
        public Bezier(double x1,double y1,double x2,double y2){this.x1=x1;this.y1=y1;this.x2=x2;this.y2=y2;EasingMode=EasingMode.EaseIn;}
        static double At(double a,double b,double t)=>3*a*t*(1-t)*(1-t)+3*b*t*t*(1-t)+t*t*t;
        protected override double EaseInCore(double x){
            if(x<=0||x>=1)return x;
            double lo=0,hi=1,t=x;
            for(int i=0;i<24;i++){
                double v=At(x1,x2,t);
                if(Math.Abs(v-x)<1e-5)break;
                if(v<x)lo=t;else hi=t;
                t=(lo+hi)/2;
            }
            return At(y1,y2,t);
        }
        protected override Freezable CreateInstanceCore()=>new Bezier(x1,y1,x2,y2);
    }
}
