using System.Diagnostics;

namespace CodeBleach.Pilot;

public static class ProcessRunner
{
    public static string Run(string dir, string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = dir, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
            info.Environment.Remove(key);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        if (!process.WaitForExit(120000))
        {
            process.Kill(true);
            throw new TimeoutException();
        }
        error.GetAwaiter().GetResult();
        if (process.ExitCode != 0) throw new InvalidDataException();
        return output.GetAwaiter().GetResult().TrimEnd();
    }

    public static string Git(string dir, params string[] args) => Run(dir, "git",
        ["--no-optional-locks", "-c", "core.hooksPath=" + Path.Combine(dir,".git","disabled-hooks-"+Guid.NewGuid()),
         "-c", "core.fsmonitor=false", ..args]);

    public static string CleanHead(string source)
    {
        if (Git(source,"rev-parse","--show-prefix") != "" ||
            Git(source,"status","--porcelain","--untracked-files=all") != "") throw new InvalidDataException();
        return Git(source,"rev-parse","HEAD");
    }
}
