using System.Runtime.InteropServices;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
namespace Frameway;
partial class Viewer {
    // HQ previews: fitted inside 480×320 (about twice the explorer tile, so they stay sharp on
    // high-DPI screens), scaled with Lanczos or bicubic, saved as high-quality JPEG.
    // "Previews" replaces the old low-resolution "Thumbnails" cache, which is removed once.
    static readonly string PreviewDir=Path.Combine(Media.Root,"Previews"),OldPreviewDir=Path.Combine(Media.Root,"Thumbnails");
    const int PreviewW=480,PreviewH=320;
    // Previews ready for WPF, keyed by file. A null entry means the file has no usable preview.
    readonly Dictionary<string,System.Windows.Media.ImageSource?> cache=new(StringComparer.OrdinalIgnoreCase);
    // Files waiting for a preview; the most recently requested (nearest or just scrolled into view) go first.
    readonly List<string> wanted=[];
    readonly CancellationTokenSource thumbCancel=new();
    readonly HashSet<string> inflight=new(StringComparer.OrdinalIgnoreCase);
    long nextTrim;
    bool demanding;
    void QueuePreviews(){
        if(index<0||closing||gallery)return;
        wanted.Clear();
        int count=Math.Min(files.Length,StripCount);
        int start=Math.Clamp(index-count/2,0,files.Length-count);
        foreach(int n in Enumerable.Range(start,count).OrderByDescending(n=>Math.Abs(n-index)))
            if(!cache.ContainsKey(files[n]))wanted.Add(files[n]);
        Fetch();
    }
    // Each preview decodes on one thread, so several run side by side: six while browsing the
    // explorer, three during playback, one while a 4K+ video is playing so it never stutters.
    void Fetch(){
        if(closing||wanted.Count==0)return;
        int slots=gallery?6:demanding&&!paused?1:3;
        for(int k=wanted.Count-1;k>=0&&inflight.Count<slots;k--){
            if(k>=wanted.Count)continue;
            string path=wanted[k];
            if(cache.ContainsKey(path)){wanted.RemoveAt(k);continue;}
            if(!inflight.Add(path))continue;
            wanted.RemoveAt(k);Fill(path);
        }
    }
    // Files whose preview failed (a slow drive, a file still copying) get another try when their folder is opened again.
    void ForgetFailedPreviews(){
        foreach(var k in cache.Where(p=>p.Value==null).Select(p=>p.Key).ToList())cache.Remove(k);
    }
    async void Fill(string path){
        System.Windows.Media.ImageSource? preview=null;
        try{
            preview=await Task.Run(async()=>{using var b=await CreatePreview(path,thumbCancel.Token);return b==null?null:Art(b);});
        }catch(OperationCanceledException){}catch(Exception ex){if(test)Log("Thumbnail: "+ex.Message);}
        inflight.Remove(path);
        if(trace)Log($"{Now} made {Path.GetFileName(path)} ok={preview!=null} shown={galleryShots.ContainsKey(path)}");
        if(closing)return;
        if(cache.Count>=480){
            var victim=cache.Keys.FirstOrDefault(k=>!wanted.Contains(k)&&k!=FileNow)??cache.Keys.First();
            cache.Remove(victim);
        }
        cache[path]=preview;
        Apply(path,preview);
        if(nextTrim<Now){nextTrim=Now+600000;_=Task.Run(TrimThumbnails);}
        Fetch();
    }
    // Copies a GDI+ preview into a frozen WPF bitmap, which may then cross from the worker thread.
    static System.Windows.Media.ImageSource Art(Bitmap b){
        using var copy=new Bitmap(b.Width,b.Height,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(copy))g.DrawImage(b,0,0,b.Width,b.Height);
        var data=copy.LockBits(new Rectangle(0,0,copy.Width,copy.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppPArgb);
        try{
            var art=System.Windows.Media.Imaging.BitmapSource.Create(copy.Width,copy.Height,96,96,System.Windows.Media.PixelFormats.Pbgra32,null,data.Scan0,data.Stride*copy.Height,data.Stride);
            art.Freeze();return art;
        }finally{copy.UnlockBits(data);}
    }
    static void TrimThumbnails(){
        try{if(Directory.Exists(OldPreviewDir))Directory.Delete(OldPreviewDir,true);}catch{}
        try{
            long size=0;
            foreach(var f in new DirectoryInfo(PreviewDir).EnumerateFiles("*.jpg").OrderByDescending(f=>f.LastWriteTimeUtc)){
                size+=f.Length;
                if(size>512L*1024*1024&&f.Name.Length==68&&f.Name[..64].All(Uri.IsHexDigit))
                    try{f.Delete();}catch(IOException){}
            }
        }catch{}
    }
    [ComImport,Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageFactory {
        [PreserveSig] int GetImage(Size size,uint flags,out IntPtr bmp);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr ctx,ref Guid id,out IImageFactory factory);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(IntPtr h);
    // Windows' own thumbnail cache: the last resort, for formats neither GDI+ nor FFmpeg can read.
    static Bitmap? CachedShellImage(string path){
        var id=typeof(IImageFactory).GUID;
        if(SHCreateItemFromParsingName(path,0,ref id,out var factory)<0)return null;
        try{
            // SIIGBF_INCACHEONLY | SIIGBF_THUMBNAILONLY
            if(factory.GetImage(new Size(PreviewW,PreviewW),0x18,out var handle)<0||handle==0)return null;
            try{return Image.FromHbitmap(handle);}finally{DeleteObject(handle);}
        }finally{Marshal.ReleaseComObject(factory);}
    }
    static readonly ImageCodecInfo Jpeg=ImageCodecInfo.GetImageEncoders().First(c=>c.FormatID==ImageFormat.Jpeg.Guid);
    static async Task<Bitmap?> CreatePreview(string path,CancellationToken token){
        string dest=Path.Combine(PreviewDir,Media.Id(path)+".jpg");
        if(File.Exists(dest)){
            try{using var input=Image.FromFile(dest);return new Bitmap(input);}catch{}
        }
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(PreviewDir);
        // Photos: decode directly, upright per EXIF, bicubic down to the preview size.
        if(Media.Photo(path)&&new FileInfo(path).Length<48000000){
            try{
                using var image=Image.FromFile(path);
                if(image.PropertyIdList.Contains(274)&&image.GetPropertyItem(274)?.Value is byte[] orientation&&orientation.Length>0){
                    var t=orientation[0] switch{3=>RotateFlipType.Rotate180FlipNone,6=>RotateFlipType.Rotate90FlipNone,8=>RotateFlipType.Rotate270FlipNone,_=>RotateFlipType.RotateNoneFlipNone};
                    image.RotateFlip(t);
                }
                double scale=Math.Min(1,Math.Min((double)PreviewW/image.Width,(double)PreviewH/image.Height));
                var output=new Bitmap(Math.Max(1,(int)Math.Round(image.Width*scale)),Math.Max(1,(int)Math.Round(image.Height*scale)));
                using(var g=Graphics.FromImage(output)){
                    g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;g.CompositingQuality=CompositingQuality.HighQuality;
                    using var wrap=new ImageAttributes();wrap.SetWrapMode(WrapMode.TileFlipXY); // no dark fringe at the edges
                    g.DrawImage(image,new Rectangle(0,0,output.Width,output.Height),0,0,image.Width,image.Height,GraphicsUnit.Pixel,wrap);
                }
                try{
                    using var q=new EncoderParameters(1);q.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,90L);
                    output.Save(dest,Jpeg,q);
                }catch{}
                return output;
            }catch{}
        }
        // Videos (and photos GDI+ can't read): first frame through FFmpeg, Lanczos-scaled, high-quality JPEG.
        token.ThrowIfCancellationRequested();
        using(var p=Media.Run("-nostdin","-loglevel","error","-threads","1","-i",path,"-an","-sn","-frames:v","1","-filter_threads","1",
            "-vf",$"scale={PreviewW}:{PreviewH}:force_original_aspect_ratio=decrease:flags=lanczos","-q:v","3","-threads","1","-f","image2pipe","-vcodec","mjpeg","-")){
            using var cts=CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(15000); // slow or sleeping drives can take a while to hand over the first frame
            using var reg=cts.Token.Register(()=>{try{p.Kill();}catch{}});
            using var buf=new MemoryStream();
            var err=p.StandardError.ReadToEndAsync();
            await p.StandardOutput.BaseStream.CopyToAsync(buf);await p.WaitForExitAsync();
            if(buf.Length>0){
                try{await File.WriteAllBytesAsync(dest,buf.ToArray());}catch{}
                buf.Position=0;using var img=Image.FromStream(buf);return new Bitmap(img);
            }
        }
        token.ThrowIfCancellationRequested();
        try{return CachedShellImage(path);}catch{return null;}
    }
}
