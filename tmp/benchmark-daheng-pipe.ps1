param([int]$Frames = 1200)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading.Tasks;
public static class DahengPipeBenchmark {
 public static async Task<string> Run(string exe, bool named, int frames, int mode) {
  string id = "btfx-bench-" + Guid.NewGuid().ToString("N");
  using var pipe = named ? new NamedPipeServerStream(id, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1024*1024) : null;
  using var p = new Process();
  p.StartInfo = new ProcessStartInfo(exe) { UseShellExecute=false, RedirectStandardInput=!named, RedirectStandardError=true, CreateNoWindow=true };
  string filter = mode == 1 ? "format=yuv420p,transpose=1,vflip" : mode == 2 ? "format=bgr0,transpose=1,vflip" : mode == 3 ? "format=bgr0" : "transpose=1,vflip";
  if(mode != 0) { p.StartInfo.ArgumentList.Add("-filter_threads"); p.StartInfo.ArgumentList.Add("2"); }
  string[] args = { "-hide_banner", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "bgr24", "-video_size", "2048x1536", "-framerate", "60", "-i", named ? @"\\.\pipe\"+id : "-", "-vf", filter, "-c:v", "h264_nvenc", "-preset", "p1", "-tune", "ll", "-rc", "constqp", "-qp", "20", "-pix_fmt", mode >= 2 ? "bgr0" : "yuv420p", "-f", "null", "-" };
  foreach (var a in args) p.StartInfo.ArgumentList.Add(a);
  p.Start(); var errors=p.StandardError.ReadToEndAsync();
  try {
   if(named) await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(10));
   Stream output = named ? (Stream)pipe : p.StandardInput.BaseStream;
   var data = new byte[2048*1536*3]; new Random(42).NextBytes(data);
   var watch=Stopwatch.StartNew();
   for(int i=0;i<frames;i++) await output.WriteAsync(data.AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
   output.Close(); await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
   return "mode="+mode+" "+(named ? "named" : "stdin")+": "+frames+" frames, "+watch.Elapsed.TotalSeconds.ToString("F2")+" sec, "+(frames/watch.Elapsed.TotalSeconds).ToString("F1")+" fps, CPU="+p.TotalProcessorTime.TotalSeconds.ToString("F2")+"s, exit="+p.ExitCode+" "+await errors;
  } finally { if(!p.HasExited) p.Kill(true); }
 }
}
'@
$exe = (Resolve-Path "$PSScriptRoot/../BTFX/ffmpeg/ffmpeg.exe").Path
foreach ($mode in @(0, 1, 2, 3)) {
    $a = [DahengPipeBenchmark]::Run($exe, $false, $Frames, $mode)
    $b = [DahengPipeBenchmark]::Run($exe, $false, $Frames, $mode)
    $a.GetAwaiter().GetResult()
    $b.GetAwaiter().GetResult()
}
