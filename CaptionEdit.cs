using System.Diagnostics;
using System.Globalization;
using System.Text;
namespace Frameway;

// Captions after they are made: trimmed to when someone is speaking, and editable two ways (the line on
// screen, or the whole .srt file in Notepad, reloaded whenever it is saved).
partial class Viewer {
    sealed record Cue(double Start,double End,string Text);
    static List<Cue> ReadSrt(string path){
        var cues=new List<Cue>();
        var blocks=File.ReadAllText(path).Replace("\r\n","\n").Split("\n\n",StringSplitOptions.RemoveEmptyEntries);
        foreach(var b in blocks){
            var lines=b.Trim('\n').Split('\n');
            int at=Array.FindIndex(lines,l=>l.Contains("-->"));
            if(at<0)continue;
            var parts=lines[at].Split("-->");
            if(parts.Length<2||!Stamp(parts[0],out var s)||!Stamp(parts[1],out var e))continue;
            cues.Add(new Cue(s,e,string.Join("\n",lines.Skip(at+1)).Trim()));
        }
        return cues;
    }
    static bool Stamp(string t,out double seconds){
        t=t.Trim().Replace(',','.');
        var ok=TimeSpan.TryParseExact(t,[@"hh\:mm\:ss\.fff",@"h\:mm\:ss\.fff",@"hh\:mm\:ss\.ff"],CultureInfo.InvariantCulture,out var ts);
        seconds=ts.TotalSeconds;return ok;
    }
    static void WriteSrt(string path,List<Cue> cues){
        static string S(double x){var t=TimeSpan.FromSeconds(Math.Max(0,x));return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";}
        var sb=new StringBuilder();int n=0;
        foreach(var c in cues.Where(c=>c.Text.Trim()!=""))sb.Append($"{++n}\n{S(c.Start)} --> {S(c.End)}\n{c.Text.Trim()}\n\n");
        File.WriteAllText(path,sb.ToString(),new UTF8Encoding(false));
    }
    static string TightMark(string srt)=>srt+".tight";

    // Whisper stretches each line until the next one starts, so text stayed up through silence. Trim every
    // line to the speech inside it, from the sound's loudness every 50 ms (a quarter second of leeway at
    // the start, a third at the end), and cap how long a line stays up at a relaxed reading pace.
    async Task Tighten(string media,string srt){
        if(!File.Exists(srt)||File.Exists(TightMark(srt)))return;
        var env=await Task.Run(()=>Envelope(media));
        if(env.Length==0)return;
        var sorted=env.OrderBy(v=>v).ToArray();
        double floor=sorted.Length>0?sorted[(int)(sorted.Length*0.2)]:0.001;
        double thr=Math.Max(floor*2.5,0.003); // about 8 dB over the quiet parts, never below -50 dBFS
        const double Step=0.05;
        var cues=ReadSrt(srt);
        var tidy=new List<Cue>();
        for(int i=0;i<cues.Count;i++){
            var c=cues[i];
            // Windows inside the line only: the one at its end belongs to the next line, which often starts right there.
            int a=(int)(c.Start/Step),b=Math.Min(env.Length-1,(int)Math.Ceiling(c.End/Step-1e-9)-1);
            int first=-1,last=-1;
            for(int k=Math.Max(0,a);k<=b;k++)if(env[k]>thr){if(first<0)first=k;last=k;}
            double s=c.Start,e=c.End;
            if(first>=0){s=Math.Max(c.Start,first*Step-0.25);e=Math.Min(c.End,(last+1)*Step+0.35);}
            double read=Math.Max(1.5,c.Text.Length/10.0+1.5);
            e=Math.Min(e,s+read);
            e=Math.Max(e,Math.Min(c.End,s+0.8));
            if(i+1<cues.Count)e=Math.Min(e,cues[i+1].Start);
            tidy.Add(c with{Start=s,End=e});
        }
        WriteSrt(srt,tidy);
        File.WriteAllText(TightMark(srt),"");
    }
    // RMS loudness per 50 ms of the file's sound (mono, 8 kHz).
    static double[] Envelope(string media){
        try{
            using var p=Media.Run("-nostdin","-v","error","-i",media,"-vn","-ac","1","-ar","8000","-f","s16le","pipe:1");
            _=p.StandardError.ReadToEndAsync();
            var outp=p.StandardOutput.BaseStream;
            var list=new List<double>();var buf=new byte[800];double sum=0;int n=0;
            int got;
            while((got=ReadFull(outp,buf))>0){
                for(int i=0;i+1<got;i+=2){double v=(short)(buf[i]|buf[i+1]<<8)/32768.0;sum+=v*v;n++;}
                if(n>=400){list.Add(Math.Sqrt(sum/n));sum=0;n=0;}
            }
            if(n>0)list.Add(Math.Sqrt(sum/n));
            p.WaitForExit();
            return list.ToArray();
        }catch{return [];}
    }
    static int ReadFull(Stream s,byte[] buf){int t=0,r;while(t<buf.Length&&(r=s.Read(buf,t,buf.Length-t))>0)t+=r;return t;}

    // Edit the line on screen (the one under the playhead, or the nearest one before it).
    void EditCaption(){
        if(!HasCaptions)return;
        var srt=CaptionPath(FileNow);
        var cues=ReadSrt(srt);
        if(cues.Count==0)return;
        mp.Set("pause","yes");
        int i=cues.FindIndex(c=>time>=c.Start&&time<c.End);
        if(i<0)i=cues.FindLastIndex(c=>c.Start<=time);
        if(i<0)i=0;
        var c=cues[i];
        var prompt=new UI.TextPrompt(Handle,"Edit caption",$"{TimeSpan.FromSeconds(c.Start):mm\\:ss} – {TimeSpan.FromSeconds(c.End):mm\\:ss}",c.Text,RectangleToScreen(ClientRectangle));
        if(prompt.ShowDialog()!=true)return;
        cues[i]=c with{Text=prompt.Value};
        WriteSrt(srt,cues);
        mp.Cmd("sub-reload");
        Tell("Caption updated");
    }
    // Open the captions in Notepad; every save shows up here right away.
    FileSystemWatcher? captionWatch;
    void EditCaptionFile(){
        if(!HasCaptions)return;
        var srt=CaptionPath(FileNow);
        captionWatch?.Dispose();
        captionWatch=new FileSystemWatcher(Path.GetDirectoryName(srt)!,Path.GetFileName(srt)){NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.Size,EnableRaisingEvents=true};
        captionWatch.Changed+=(_,_)=>BeginInvoke(()=>{if(!closing&&mp!=null&&HasCaptions&&CaptionPath(FileNow)==srt){mp.Cmd("sub-reload");Tell("Captions reloaded");}});
        try{Process.Start(new ProcessStartInfo("notepad.exe",$"\"{srt}\""){UseShellExecute=true});}
        catch(Exception ex){Tell("Can't open the captions file: "+ex.Message);}
    }
}
