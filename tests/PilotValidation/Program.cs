using System.Diagnostics;
using System.Net.NetworkInformation;
using CodeBleach.Pilot;
using Microsoft.Playwright;
using static CodeBleach.Pilot.ProcessRunner;

namespace PilotValidation;

internal static class Program
{
    // This executable builds only the repository-owned synthetic fixture. There is no input tree argument.
    static async Task<int> Main(string[] args)
    {
        bool rehearsal = args is ["--rehearsal"];
        if (!rehearsal && args.Length != 0) return 2;
        if (!rehearsal && (!OperatingSystem.IsWindows() || NetworkInterface.GetIsNetworkAvailable()))
        {
            Console.Error.WriteLine("Use a disposable Windows VM with network adapters disconnected.");
            return 2;
        }
        var browser = Environment.GetEnvironmentVariable("CODEBLEACH_BROWSER");
        if (browser == null || !File.Exists(browser)) return 2;
        var tests = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../.."));
        var source = Path.Combine(tests,"pilot");
        var workspace = Directory.CreateTempSubdirectory("cb-validation-").FullName;
        try
        {
            var state=Directory.CreateDirectory(Path.Combine(workspace,"state")).FullName;
            var original=Path.Combine(workspace,"original");
            var output=Path.Combine(workspace,"output");
            var restored=Path.Combine(workspace,"restored");
            var copy=Path.Combine(workspace,"masked");
            var rules=new Rules(["OrnekKent","ÖrnekKent","OK"],new(){["ornekkent.test"]="node.invalid"});
            var files = File.ReadAllLines(Path.Combine(tests,"pilot-files.txt")).Select(relative =>
            {
                if (!relative.StartsWith("./", StringComparison.Ordinal)) throw new InvalidDataException();
                var name = relative[2..];
                var path = Inventory.Resolve(source,name);
                var bytes = File.ReadAllBytes(path);
                var item = new Item(name,"text",File.ReadAllText(path),bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
                if (!item.Bytes.SequenceEqual(bytes)) throw new InvalidDataException();
                return item;
            }).ToList();
            var (book,masked)=Mask.Prepare(source,"fixture",rules,files);
            Inventory.Stage(source,state,output,masked,p=>Transfer.Audit(p,book,rules,state,default),default);
            var map = new Mask(book.Map);
            var disk = Inventory.Read(output);
            var rebuilt = disk.Select(i=>i with {Path=map.Decode(i.Path),Text=map.Decode(i.Text)}).ToArray();
            if (!files.OrderBy(i=>i.Path).SequenceEqual(rebuilt.OrderBy(i=>i.Path))) throw new InvalidDataException();
            Inventory.Stage(source,state,original,files,_=>{},default);
            Inventory.Stage(source,state,copy,disk,_=>{},default);
            Inventory.Stage(source,state,restored,rebuilt,_=>{},default);
            var config=Path.Combine(state,"offline.config");
            File.WriteAllText(config,"<configuration><packageSources><clear /></packageSources></configuration>");
            using var playwright = await Playwright.CreateAsync();
            await using var chromium = await playwright.Chromium.LaunchAsync(new()
            {
                ExecutablePath = browser, Headless = true,
                Args = ["--disable-background-networking","--no-first-run"]
            });
            foreach (var tree in new[] {original,copy,restored})
            {
                if (!rehearsal && NetworkInterface.GetIsNetworkAvailable()) throw new InvalidOperationException();
                Console.WriteLine(Path.GetFileName(tree));
                Run(tree,"dotnet","restore","Pilot.slnx","-m:1","--configfile",config,"-p:NuGetAudit=false");
                Run(tree,"dotnet","build","Pilot.slnx","-c","Release","--no-restore","-m:1");
                Run(tree,"dotnet","test","Pilot.slnx","-c","Release","--no-build","-m:1");
                await Smoke(tree,chromium);
                Console.WriteLine("Build, tests, MVC and Blazor DOM passed.");
            }
            Transfer.Check(output,book,rules,default);
            if (!rehearsal && NetworkInterface.GetIsNetworkAvailable()) throw new InvalidOperationException();
            Console.WriteLine(rehearsal ? "Rehearsal only. Isolation not certified." : "Disconnected Windows fixture passed.");
            return 0;
        }
        finally { Directory.Delete(workspace,true); }
    }

    static async Task Smoke(string tree, IBrowser browser)
    {
        const string loopback="http://127.0.0.1:0";
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(loopback).UseSetting(WebHostDefaults.StaticWebAssetsKey,
            Path.Combine(tree,"Client/bin/Release/net10.0/Client.staticwebassets.runtime.json")).UseStaticWebAssets();
        await using var wasm = builder.Build();
        wasm.UseDefaultFiles();
        wasm.UseStaticFiles(new StaticFileOptions { ServeUnknownFileTypes=true });
        await wasm.StartAsync();
        using var mvc = Process.Start(new ProcessStartInfo("dotnet")
        {
            WorkingDirectory=Path.Combine(tree,"Web"), UseShellExecute=false, RedirectStandardOutput=true,
            ArgumentList={"bin/Release/net10.0/Web.dll","--urls",loopback}
        })!;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            const string prefix="http://127.0.0.1:";
            string address;
            while (true)
            {
                var line=await mvc.StandardOutput.ReadLineAsync(timeout.Token) ?? throw new InvalidOperationException();
                int start=line.IndexOf(prefix,StringComparison.Ordinal);
                if (start>=0) { address=line[start..].Trim(); break; }
            }
            var drain = mvc.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            foreach (var url in new[]{address,wasm.Urls.Single()})
            {
                await using var context=await browser.NewContextAsync(new(){ServiceWorkers=ServiceWorkerPolicy.Block});
                var page=await context.NewPageAsync();
                bool blocked=false;
                await page.RouteAsync("**/*",route =>
                {
                    if (route.Request.Url.StartsWith(url+"/",StringComparison.Ordinal)) return route.ContinueAsync();
                    blocked=true;
                    return route.AbortAsync();
                });
                await page.GotoAsync(url+"/");
                await page.GetByText("Total 3",new(){Exact=true}).WaitForAsync(new(){State=WaitForSelectorState.Attached});
                if (blocked) throw new InvalidDataException();
            }
            mvc.Kill(true);
            await drain;
        }
        finally
        {
            if (!mvc.HasExited) mvc.Kill(true);
            await mvc.WaitForExitAsync();
            await wasm.StopAsync();
        }
    }
}
