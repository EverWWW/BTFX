using BTFX.Models.Camera;
using BTFX.Services.Implementations;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Xunit;

namespace BTFX.Tests;

public class DahengRecordingFinalizeTests
{
    [Fact]
    public async Task TwentySecondVideoKeepsAllFramesAfterRotationAndFlip()
    {
        var ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        var ffprobe = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffprobe.exe");
        var directory = Path.Combine(Path.GetTempPath(), "btfx-finalize-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var source = Path.Combine(directory, "capture.mp4");
        var output = Path.Combine(directory, "result.mp4");
        try
        {
            await Run(ffmpeg, ["-y", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=60",
                "-frames:v", "1200", "-c:v", "libx264", "-preset", "ultrafast", source]);
            var args = DahengCameraRecordingService.BuildFinalizeArguments(source, output,
                new CameraTransformOptions { Orientation = CameraOrientation.PortraitClockwise, FlipHorizontal = true }, false);
            await Run(ffmpeg, args);
            var metadata = await Run(ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_entries",
                "stream=width,height,nb_frames,duration,avg_frame_rate,pix_fmt", "-of", "json", output]);
            using var json = JsonDocument.Parse(metadata);
            var stream = json.RootElement.GetProperty("streams")[0];
            Assert.Equal(240, stream.GetProperty("width").GetInt32());
            Assert.Equal(320, stream.GetProperty("height").GetInt32());
            Assert.Equal("1200", stream.GetProperty("nb_frames").GetString());
            Assert.Equal("20.000000", stream.GetProperty("duration").GetString());
            Assert.Equal("60/1", stream.GetProperty("avg_frame_rate").GetString());
            Assert.Equal("yuv420p", stream.GetProperty("pix_fmt").GetString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<string> Run(string executable, IReadOnlyList<string> args)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true
            }
        };
        foreach (var argument in args) process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(process.ExitCode == 0, await error);
            return await output;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinalizationPreservesTimestampsAndUsesRequestedEncoder(bool gpu)
    {
        var args = DahengCameraRecordingService.BuildFinalizeArguments("input with spaces.mp4", "output.mp4",
            new CameraTransformOptions { Orientation = CameraOrientation.PortraitClockwise, FlipHorizontal = true }, gpu).ToList();
        Assert.Equal("input with spaces.mp4", args[args.IndexOf("-i") + 1]);
        Assert.Equal("transpose=1,vflip", args[args.IndexOf("-vf") + 1]);
        Assert.Equal("passthrough", args[args.IndexOf("-fps_mode") + 1]);
        Assert.Equal(gpu ? "h264_nvenc" : "libx264", args[args.IndexOf("-c:v") + 1]);
        Assert.Equal("yuv420p", args[args.IndexOf("-pix_fmt") + 1]);
        Assert.DoesNotContain("-r", args);
        Assert.DoesNotContain("-t", args);
        Assert.Equal("output.mp4", args[^1]);
    }
}
