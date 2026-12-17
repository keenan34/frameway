namespace Frameway;
partial class Viewer {
    void Log(string s)=>File.AppendAllText(Path.Combine(Media.Root,"check.log"),s+Environment.NewLine);
    async Task Test(string folder){
        Log("Start "+DateTime.Now);
        mp.Set("mute","yes");prefs.Advance=false;
        files=Directory.GetFiles(Path.GetFullPath(folder)).Where(Media.Valid).Order().ToArray();
        foreach(var file in files){
            if(file.EndsWith("check.mov"))continue;
            Play(Array.IndexOf(files,file));long wall=Now;
            while((!loaded||mp.Get("eof-reached")!="yes")&&Now-wall<10000){
                await Task.Delay(100);if(photo&&loaded)break;
            }
            Log($"{Path.GetFileName(file)} loaded={loaded} {resolution} {mp.Get("video-format")} {mp.Get("hwdec-current")} t={time}/{duration} wall={Now-wall}ms drops={mp.Get("frame-drop-count")} decoderDrops={mp.Get("decoder-frame-drop-count")}");
            if(loaded){
                info=true;guide=16/9d;Overlay();SetLook(true);await Task.Delay(350);SetLook(false);info=false;guide=0;Overlay();
                if(!photo){Seek(1);await Task.Delay(300);Log("seek "+mp.Get("time-pos"));Frame(true);await Task.Delay(200);Log("frame "+mp.Get("time-pos"));}
            }
        }
        Gallery();await Task.Delay(150);Gallery();Strip();Strip();
        Step(-1);await Task.Delay(500);
        Log("Navigation "+mp.Get("path"));Log("Done");Close();
    }
}

