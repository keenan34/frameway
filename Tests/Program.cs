using System.IO;
using System.Diagnostics;
using System.Text.Json;
using Frameway.Edit;

// Frameway editor tests. Each check prints a line; the exit code is the number of failures.
static class Tests {
    static int failed;
    static readonly string CutLite=Environment.GetEnvironmentVariable("CUTLITE")??@"C:\Users\Keenan\Desktop\CutLite";
    static void Check(string name,bool ok,string detail=""){
        Console.WriteLine($"{(ok?"pass":"FAIL")}  {name}{(detail==""?"":"  ("+detail+")")}");
        if(!ok)failed++;
    }
    // Runs a script with CutLite's modules and returns its stdout (JSON).
    static string? Node(string script){
        if(!Directory.Exists(CutLite))return null;
        var info=new ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,WorkingDirectory=CutLite};
        info.ArgumentList.Add("-e");info.ArgumentList.Add(script);
        try{
            using var p=Process.Start(info)!;
            var output=p.StandardOutput.ReadToEnd();var error=p.StandardError.ReadToEnd();
            p.WaitForExit();
            if(p.ExitCode!=0){Console.WriteLine(error);return null;}
            return output;
        }catch{return null;}
    }
    static int Main(){
        GradeMatchesCutLite();
        ProjectOperations();
        Console.WriteLine(failed==0?"\nAll checks passed.":$"\n{failed} check(s) failed.");
        return failed;
    }

    // Color: every profile, with and without a correction, at a spread of input colors, against lib/color.js.
    static readonly (string name,GradeSettings grade)[] Grades=[
        ("none",new()),
        ("light",new(){Exposure=1.3,Contrast=25,Highlights=-40,Shadows=30}),
        ("balance",new(){Temperature=35,Tint=-20,Saturation=-30,Hue=25,Red=10,Green=-5,Blue=15}),
        ("filmic",new(){Filmic=true,Exposure=-0.7,Saturation=20}),
    ];
    static void GradeMatchesCutLite(){
        var points=new List<double[]>();
        for(int i=0;i<=4;i++)for(int j=0;j<=4;j++)for(int k=0;k<=4;k++)points.Add([i/4.0,j/4.0,k/4.0]);
        points.Add([0.42,0.42,0.42]);points.Add([0.6,0.3,0.2]);
        var profiles=Grade.Profiles.Select(p=>p.id==""?"rec709":p.id).ToArray();
        var cases=profiles.SelectMany(p=>Grades.Select(g=>(p,g.name,g.grade))).ToArray();
        var json=JsonSerializer.Serialize(new{cases=cases.Select(c=>new object[]{c.p,c.grade}),points},Editor.Json);
        var output=Node($$"""
            const {correction}=require('./lib/color.js');
            const input={{json}};
            console.log(JSON.stringify(input.cases.map(([p,g])=>{const t=correction(p,g);return input.points.map(([r,gg,b])=>t(r,gg,b));})));
            """);
        if(output==null){Check("color matches CutLite",false,"Node or CutLite not found");return;}
        var expected=JsonSerializer.Deserialize<double?[][][]>(output)!;
        Span<double> o=stackalloc double[3];
        for(int c=0;c<cases.Length;c++){
            var t=Grade.Correction(cases[c].p,cases[c].grade);
            double worst=0;
            for(int i=0;i<points.Count;i++){
                t(points[i][0],points[i][1],points[i][2],o);
                for(int ch=0;ch<3;ch++){
                    double? want=expected[c][i][ch];
                    // JSON has no NaN: CutLite's NaN comes back as null.
                    double diff=want==null?(double.IsNaN(o[ch])?0:1):Math.Abs(o[ch]-want.Value);
                    worst=Math.Max(worst,diff);
                }
            }
            Check($"color {cases[c].p} {cases[c].name}",worst<1e-9,$"max diff {worst:0.###e+0}");
        }
    }

    static void ProjectOperations(){
        var e=new Editor();
        var media=new MediaItem{Id="m1",Path=@"C:\clip.mov",Name="clip.mov",Kind="video",HasVideo=true,HasAudio=true,Duration=10,Width=3840,Height=2160,Fps=59.94};
        var made=e.AddToTimeline(media,"V1",0);
        Check("adding a clip makes linked video and audio",made.Count==2&&made[0].LinkId!=null&&made[0].LinkId==made[1].LinkId&&made[1].TrackId=="A1");
        e.SetPlayhead(4);
        e.Select([]);
        Check("split at playhead splits both linked clips",e.SplitAtPlayhead()&&e.Project.Clips.Count==4);
        var right=e.Project.Clips.Where(c=>c.Start==4).ToList();
        Check("right halves start at the cut, source moves on",right.Count==2&&right.All(c=>Math.Abs(c.SourceIn-4)<1e-9&&Math.Abs(c.Duration-6)<1e-9));
        Check("right halves are linked to each other, not the left",right[0].LinkId!=null&&right[0].LinkId==right[1].LinkId&&right[0].LinkId!=made[0].LinkId);
        e.Select([made[0].Id]);
        e.DeleteSelected(ripple:true);
        Check("ripple delete closes the gap on both tracks",e.Project.Clips.Count==2&&e.Project.Clips.All(c=>c.Start==0));
        e.Undo();
        Check("undo brings the deleted clips back",e.Project.Clips.Count==4);
        e.Redo();
        Check("redo removes them again",e.Project.Clips.Count==2);
        var v=e.Project.Clips.First(c=>c.Type=="video");
        e.Update(v.Id,c=>c.Speed=2,history:true);
        Check("speed 2x halves the clip and its partner",e.Project.Clips.All(c=>Math.Abs(c.Duration-3)<1e-9&&c.Speed==2));
        e.Select([v.Id]);e.Unlink();
        Check("unlink clears the link on the selection",e.Project.Clips.All(c=>c.LinkId==null));
        var title=e.AddTitle(1);
        Check("a title goes on V2 for 4 seconds",title.TrackId=="V2"&&title.Duration==4&&title.Text!=null);
        var json=e.Save();
        var back=Editor.Parse(json)!;
        Check("project survives a save and load",back.Clips.Count==e.Project.Clips.Count&&back.Media.Count==1&&json.Contains("\"sourceIn\""));
        Check("timecode",Editor.Timecode(3661.5,30)=="01:01:01:15",Editor.Timecode(3661.5,30));
    }
}
