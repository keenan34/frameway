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
    // Whisper's own timings, kept so the trimming can be retuned without making the captions again.
    static string Original(string srt)=>srt+".whisper";
    // Raise when the trimming rules change: captions trimmed by an older version are trimmed again.
    const string TrimVersion="5";

    // Whisper stretches each line until the next one starts, so text stayed up through silence. Trim every
    // line to the speech inside it, from the sound's loudness every 50 ms (a quarter second of leeway at
    // the start, a third at the end), and cap how long a line stays up at a relaxed reading pace.
    async Task Tighten(string media,string srt){
        if(!File.Exists(srt))return;
        var mark=TightMark(srt);
        // Already trimmed by these rules, or edited by hand (then the timings are yours to keep).
        if(File.Exists(mark)&&File.ReadAllText(mark).Trim() is TrimVersion or "edited")return;
        // First trim: keep Whisper's timings. (Captions trimmed by version 1 have no copy; their
        // lines only got shorter, so starting again from them is still safe.)
        if(!File.Exists(Original(srt)))File.Copy(srt,Original(srt));
        var env=await Task.Run(()=>Envelope(media));
        if(env.Length==0)return;
        var sorted=env.OrderBy(v=>v).ToArray();
        double floor=sorted.Length>0?sorted[(int)(sorted.Length*0.2)]:0.001;
        double thr=Math.Max(floor*3.5,0.004); // about 11 dB over the room's own noise, never below -48 dBFS
        const double Step=0.05;
        var cues=ReadSrt(Original(srt));
        // Speech means at least three loud windows in a row (0.15 s): a single bump or click doesn't count.
        var loud=new bool[env.Length];
        for(int k=0;k+2<env.Length;k++)if(env[k]>thr&&env[k+1]>thr&&env[k+2]>thr)loud[k]=loud[k+1]=loud[k+2]=true;
        var tidy=new List<Cue>();
        for(int i=0;i<cues.Count;i++){
            var c=cues[i];
            // Windows inside the line only: the one at its end belongs to the next line, which often starts right there.
            int a=(int)(c.Start/Step),b=Math.Min(env.Length-1,(int)Math.Ceiling(c.End/Step-1e-9)-1);
            int first=-1,last=-1;
            for(int k=Math.Max(0,a);k<=b;k++)if(loud[k]){if(first<0)first=k;last=k;}
            double s=c.Start,e=c.End;
            if(first>=0){s=Math.Max(c.Start,first*Step);e=Math.Min(c.End,(last+1)*Step+0.35);}
            // Whisper often starts a line a little after the voice does. If speech is already going at the
            // line's start, walk back (up to 0.6 s, never into the previous line) to where it began.
            if(first>=0&&first<=a+1){
                double floorT=i>0?tidy[^1].End:0;
                int k=first,stop=Math.Max(0,(int)Math.Ceiling(Math.Max(floorT,c.Start-0.6)/Step));
                while(k-1>=stop&&loud[k-1])k--;
                if(k<first)s=Math.Max(floorT,k*Step);
            }
            // The voice comes first: the text follows 0.4 s after the speech starts (as preferred), but a
            // line always keeps at least 0.8 s on screen.
            if(first>=0)s=Math.Min(s+0.4,Math.Max(s,e-0.8));
            double read=Math.Max(1.5,c.Text.Length/10.0+1.5);
            e=Math.Min(e,s+read);
            e=Math.Max(e,Math.Min(c.End,s+0.8));
            if(i+1<cues.Count)e=Math.Min(e,cues[i+1].Start);
            tidy.Add(c with{Start=s,End=e});
        }
        WriteSrt(srt,tidy);
        File.WriteAllText(mark,TrimVersion);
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
        // Like the file pickers: show the pointer and hold off auto-hide while the card is open.
        bool saved;
        dialogOpen=true;Wake();Pointer(false);
        try{saved=prompt.ShowDialog()==true;}
        finally{dialogOpen=false;lastMove=Now;}
        if(!saved)return;
        cues[i]=c with{Text=prompt.Value};
        WriteSrt(srt,cues);
        File.WriteAllText(TightMark(srt),"edited");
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
        captionWatch.Changed+=(_,_)=>BeginInvoke(()=>{if(!closing&&mp!=null&&HasCaptions&&CaptionPath(FileNow)==srt){try{File.WriteAllText(TightMark(srt),"edited");}catch{}mp.Cmd("sub-reload");Tell("Captions reloaded");}});
        try{Process.Start(new ProcessStartInfo("notepad.exe",$"\"{srt}\""){UseShellExecute=true});}
        catch(Exception ex){Tell("Can't open the captions file: "+ex.Message);}
    }
}
