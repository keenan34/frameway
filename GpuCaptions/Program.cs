using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;
using System.Text;
if(args.Length!=3)return 2;
RuntimeOptions.RuntimeLibraryOrder=[RuntimeLibrary.Vulkan];
using var logger=LogProvider.AddLogger((level,msg)=>Console.Error.WriteLine(msg.Trim()));
using var factory=WhisperFactory.FromPath(args[0],new WhisperFactoryOptions{UseGpu=true,GpuDevice=0});
using var processor=factory.CreateBuilder().WithLanguage("auto")
    .WithProgressHandler(n=>Console.Error.WriteLine($"progress = {n}%")).Build();
Console.Error.WriteLine("Runtime: "+RuntimeOptions.LoadedLibrary);
await using var audio=File.OpenRead(args[1]);
await using var writer=new StreamWriter(args[2],false,new UTF8Encoding(false));
int count=0;
static string Stamp(TimeSpan t)=>$"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";
await foreach(var segment in processor.ProcessAsync(audio)){
    var text=segment.Text.Trim();
    if(text.Length==0)continue;
    await writer.WriteLineAsync($"{++count}\n{Stamp(segment.Start)} --> {Stamp(segment.End)}\n{text}\n");
}
return count>0?0:3;
