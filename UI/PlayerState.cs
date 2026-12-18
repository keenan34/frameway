using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
namespace Frameway.UI;

public abstract class Notify:INotifyPropertyChanged {
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field,T value,[CallerMemberName] string? name=null){
        if(EqualityComparer<T>.Default.Equals(field,value))return false;
        field=value;Raise(name);return true;
    }
    protected void Raise(string? name)=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));
}

// Everything the glass controls, home screen and gallery display. The Viewer pushes values in;
// the views call back through the actions at the bottom.
public sealed class PlayerState:Notify {
    string title="",counter="",notice="",elapsed="0:00",total="0:00",caption="",speed="1×";
    string playGlyph="",playHint="Play  (Space)",starGlyph="",volumeGlyph="",fullGlyph="",fullHint="Full screen  (Enter)";
    string folder="",count="",sortLabel="Name",filterLabel="All types",infoLabels="",infoValues="";
    bool photo,starred,tools,info,gallery,pinned,proxy,speedOn;
    double position,level;
    Shot[] strip=[];
    RecentItem[] recent=[];
    public string Title{get=>title;set=>Set(ref title,value);}
    public string Counter{get=>counter;set=>Set(ref counter,value);}
    public string Notice{get=>notice;set{if(Set(ref notice,value))Raise(nameof(HasNotice));}}
    public bool HasNotice=>notice!="";
    public string Elapsed{get=>elapsed;set=>Set(ref elapsed,value);}
    public string Total{get=>total;set=>Set(ref total,value);}
    public string Caption{get=>caption;set=>Set(ref caption,value);}
    public string Speed{get=>speed;set=>Set(ref speed,value);}
    public bool SpeedOn{get=>speedOn;set=>Set(ref speedOn,value);}
    public string PlayGlyph{get=>playGlyph;set=>Set(ref playGlyph,value);}
    public string PlayHint{get=>playHint;set=>Set(ref playHint,value);}
    public string StarGlyph{get=>starGlyph;set=>Set(ref starGlyph,value);}
    public string VolumeGlyph{get=>volumeGlyph;set=>Set(ref volumeGlyph,value);}
    public string FullGlyph{get=>fullGlyph;set=>Set(ref fullGlyph,value);}
    public string FullHint{get=>fullHint;set=>Set(ref fullHint,value);}
    public bool Photo{get=>photo;set{if(Set(ref photo,value))Raise(nameof(Video));}}
    public bool Video=>!photo;
    public bool Starred{get=>starred;set=>Set(ref starred,value);}
    public bool Tools{get=>tools;set=>Set(ref tools,value);}
    public bool Info{get=>info;set=>Set(ref info,value);}
    public bool Gallery{get=>gallery;set=>Set(ref gallery,value);}
    public bool Pinned{get=>pinned;set=>Set(ref pinned,value);}
    public bool Proxy{get=>proxy;set=>Set(ref proxy,value);}
    public double Position{get=>position;set=>Set(ref position,value);}
    public double Level{get=>level;set=>Set(ref level,value);}
    public Shot[] Strip{get=>strip;set=>Set(ref strip,value);}
    public RecentItem[] Recent{get=>recent;set{if(Set(ref recent,value))Raise(nameof(HasRecent));}}
    public bool HasRecent=>recent.Length>0;
    public string Folder{get=>folder;set=>Set(ref folder,value);}
    public string Count{get=>count;set=>Set(ref count,value);}
    public string SortLabel{get=>sortLabel;set=>Set(ref sortLabel,value);}
    public string FilterLabel{get=>filterLabel;set=>Set(ref filterLabel,value);}
    // Explorer tile width in pixels; the view reports slider moves back through TileSized (final=true on release).
    public double TileWidth{get;set;}=208;
    public Action<double,bool>? TileSized;
    public string InfoLabels{get=>infoLabels;set=>Set(ref infoLabels,value);}
    public string InfoValues{get=>infoValues;set=>Set(ref infoValues,value);}

    // Adjust panel: slider positions are 0..1, the texts are what the viewer reads.
    double exposureLevel=.5,contrastLevel=.5,saturationLevel=.5;
    string exposureText="0 EV",contrastText="0",saturationText="0";
    bool adjusted;
    public double ExposureLevel{get=>exposureLevel;set=>Set(ref exposureLevel,value);}
    public double ContrastLevel{get=>contrastLevel;set=>Set(ref contrastLevel,value);}
    public double SaturationLevel{get=>saturationLevel;set=>Set(ref saturationLevel,value);}
    public string ExposureText{get=>exposureText;set=>Set(ref exposureText,value);}
    public string ContrastText{get=>contrastText;set=>Set(ref contrastText,value);}
    public string SaturationText{get=>saturationText;set=>Set(ref saturationText,value);}
    double strengthLevel=1;
    string strengthText="100%";
    public double StrengthLevel{get=>strengthLevel;set=>Set(ref strengthLevel,value);}
    public string StrengthText{get=>strengthText;set=>Set(ref strengthText,value);}
    public bool Adjusted{get=>adjusted;set=>Set(ref adjusted,value);}
    bool adjustOn,lutOn,captionsOn;
    public bool CaptionsOn{get=>captionsOn;set=>Set(ref captionsOn,value);}
    public bool LutOn{get=>lutOn;set=>Set(ref lutOn,value);}
    // A look LUT is showing, so its strength slider applies.
    bool lookOn;
    public bool LookOn{get=>lookOn;set=>Set(ref lookOn,value);}
    public bool AdjustOn{get=>adjustOn;set=>Set(ref adjustOn,value);}
    public Action<string,double>? Adjust;

    // Media explorer
    Crumb[] crumbs=[];
    string backHint="Back to player  (Esc)";
    bool canUp;
    public Crumb[] Crumbs{get=>crumbs;set=>Set(ref crumbs,value);}
    public string BackHint{get=>backHint;set=>Set(ref backHint,value);}
    public bool CanUp{get=>canUp;set=>Set(ref canUp,value);}
    public Action<string?>? Browse;
    public Action<FolderCard>? WantFolder;
    public Action<int>? PickBrowsed;
    public Action<string>? WantFile;

    public Action<string,UIElement?>? Act;
    public Action<int>? Pick, Want;
    public Action<string[]>? Open;
    public Action<double,bool>? Seek;
    public Action<double>? Volume;
}

public sealed class Shot:Notify {
    public Shot(int index,string path,bool video){Index=index;Path=path;Video=video;Name=System.IO.Path.GetFileNameWithoutExtension(path);}
    public int Index{get;}
    public string Path{get;}
    public string Name{get;}
    public bool Video{get;}
    public string Glyph=>Video?"":"";
    ImageSource? image;
    bool current,starred;
    public ImageSource? Image{get=>image;set{if(Set(ref image,value))Raise(nameof(Waiting));}}
    public bool Waiting=>image==null;
    public bool Current{get=>current;set=>Set(ref current,value);}
    public bool Starred{get=>starred;set=>Set(ref starred,value);}
}

public sealed record RecentItem(string Path,string Name,string Folder,string Glyph);

// A folder or drive in the media explorer. The four images form its contact-sheet cover:
// the first clips inside, filled in as their thumbnails arrive.
public sealed class FolderCard:Notify {
    public FolderCard(string path,string name,bool drive,string detail=""){Path=path;Name=name;Drive=drive;this.detail=detail;}
    public string Path{get;}
    public string Name{get;}
    public bool Drive{get;}
    public string Glyph=>Drive?"":"";
    public bool Requested{get;set;}
    string detail;
    bool hasMedia;
    ImageSource? a,b,c,d;
    public string Detail{get=>detail;set=>Set(ref detail,value);}
    public bool HasMedia{get=>hasMedia;set{if(Set(ref hasMedia,value))Raise(nameof(NoMedia));}}
    public bool NoMedia=>!hasMedia;
    public ImageSource? A{get=>a;set=>Set(ref a,value);}
    public ImageSource? B{get=>b;set=>Set(ref b,value);}
    public ImageSource? C{get=>c;set=>Set(ref c,value);}
    public ImageSource? D{get=>d;set=>Set(ref d,value);}
    public void Cover(int slot,ImageSource? image){
        switch(slot){case 0:A=image;break;case 1:B=image;break;case 2:C=image;break;default:D=image;break;}
    }
}

// One step of the path trail above the folder title; a null path is "This PC".
public sealed record Crumb(string Name,string? Path);

// The explorer grid is a list of rows: a section caption, a row of folders, or a row of clips.
public sealed record SectionRow(string Title);
public sealed record FolderRow(FolderCard[] Items);
public sealed record ClipRow(Shot[] Items);
