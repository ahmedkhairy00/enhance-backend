using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Media;

public sealed record FfmpegResult(bool Success, string Output, string Error);

public sealed class FfmpegRunner
{
    private readonly MediaOptions _options;
    public FfmpegRunner(IOptions<MediaOptions> options) => _options = options.Value;

    public async Task<FfmpegResult> RunAsync(string executable, IEnumerable<string> arguments, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(psi);
            if (process is null) return new FfmpegResult(false, string.Empty, "process could not start");

            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return new FfmpegResult(process.ExitCode == 0, await stdout, await stderr);
        }
        catch (Exception ex)
        {
            return new FfmpegResult(false, string.Empty, ex.Message);
        }
    }

    public Task<FfmpegResult> FfmpegAsync(IEnumerable<string> args, CancellationToken ct = default) =>
        RunAsync(_options.FFmpegPath, args, ct);

    public async Task<double?> ProbeDurationAsync(string path, CancellationToken ct = default)
    {
        var result = await RunAsync(_options.FFprobePath,
            new[] { "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", path }, ct);
        if (!result.Success) return null;
        return double.TryParse(result.Output.Trim(), out var seconds) ? seconds : null;
    }
}
