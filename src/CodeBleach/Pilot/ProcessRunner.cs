using System.Diagnostics;

namespace CodeBleach.Pilot;

public static class ProcessRunner
{
    public static string Run(string dir, string exe, params string[] args) => System.Text.Encoding.UTF8.GetString(Bytes(dir,exe,args)).TrimEnd();

    public static byte[] Bytes(string dir, string exe, params string[] args)
    {
        var result=Capture(dir,exe,args);
        if (result.ExitCode!=0) throw new InvalidDataException();
        return result.Output;
    }

    internal static (int ExitCode,byte[] Output) Capture(string dir,string exe,string[] args,int? limit=null,params string[] unset)
    {
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = dir, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
            info.Environment.Remove(key);
        foreach (var key in unset) info.Environment.Remove(key);
        using var process = Process.Start(info)!;
        using var buffer = new MemoryStream();
        var stdout = process.StandardOutput.BaseStream;
        var output = limit is int max ? CopyLimited(stdout,buffer,max) : stdout.CopyToAsync(buffer);
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        if (!process.WaitForExit(120000))
        {
            process.Kill(true);
            throw new TimeoutException();
        }
        error.GetAwaiter().GetResult();
        output.GetAwaiter().GetResult();
        return (process.ExitCode,buffer.ToArray());
    }

    static async Task CopyLimited(Stream input,MemoryStream destination,int limit)
    {
        byte[] chunk=new byte[81920];
        int read;
        while ((read=await input.ReadAsync(chunk))>0)
        {
            if (destination.Length+read>limit)
            {
                // Keep draining the pipe so the child can finish even on an oversized report.
                await input.CopyToAsync(Stream.Null);
                throw new InvalidDataException();
            }
            destination.Write(chunk,0,read);
        }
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
