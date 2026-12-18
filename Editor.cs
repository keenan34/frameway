using Frameway.UI;
namespace Frameway;

// Frameway Edit, from the player's side: E or the pencil button pauses the clip and opens the editor
// with it on the timeline (at the same moment) and its folder in Media; Back or Esc returns here.
partial class Viewer {
    EditorView? editView;
    bool editing;
    string? editArg;
    // file: open this one instead of the clip playing (--edit <file>).
    async void Edit(string? file=null){
        if(editing)return;
        bool own=file!=null;
        file??=index>=0?FileNow:null;
        double at=!own&&index>=0&&!photo?time:0;
        if(mp!=null&&index>=0)mp.Set("pause","yes");
        gallery=false;editing=true;peek=false;
        if(editView==null){
            editView=new EditorView{
                Thumb=p=>cache.GetValueOrDefault(p),
                WantThumb=WantFile,
                Luts=()=>prefs.Luts,
                Ask=d=>Ask(d)==DialogResult.OK,
                Back=LeaveEdit,
            };
        }
        LayoutPlayer();
        host.Focus();
        var folder=own?Directory.EnumerateFiles(Path.GetDirectoryName(file!)!).Where(Media.Shown).OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToArray()
            :index>=0?files:browseFiles;
        await editView.Start(file,at,folder,rotation);
    }
    void LeaveEdit(){
        if(!editing)return;
        editing=false;
        LayoutPlayer();
        Focus();
    }
}
