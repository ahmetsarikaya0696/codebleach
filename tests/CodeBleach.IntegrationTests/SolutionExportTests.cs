using System.IO.Compression;
using System.Text;
using CodeBleach.Pilot;
using CodeBleach.Solutions;
using static CodeBleach.Pilot.ProcessRunner;

public sealed class LocalFeedFactAttribute : FactAttribute
{
    public LocalFeedFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("CODEBLEACH_GITLEAKS")))
            Skip = "Configure a trusted CODEBLEACH_GITLEAKS executable for the SDK regression.";
    }
}

public sealed class SolutionExportTests : IDisposable
{
    readonly string lab=Directory.CreateTempSubdirectory().FullName;
    public void Dispose()=>Directory.Delete(lab,true);

    string Write(string relative,string content)
    {
        string path=Path.Combine(lab,relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,content);
        return path;
    }

    [LocalFeedFact]
    public async Task BuildsWithOnlyTheRepackedDirectAndTransitivePackages()
    {
        var feed=Directory.CreateDirectory(Path.Combine(lab,"feed")).FullName;
        var config=Write("NuGet.Config","""<configuration><packageSources><clear/><add key="Local" value="./feed"/></packageSources></configuration>""");
        var sdk="""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Company>OrnekKent</Company><Authors>FixtureAuthor</Authors><Version>1.2.3</Version></PropertyGroup>""";
        var first=Write("Base/OrnekKent.Base.csproj",sdk+"</Project>");
        Write("Base/Class.cs","namespace OrnekKent.Base; public static class OrnekKentMath { public static int Twice(int x)=>x*2; }");
        var second=Write("Helpers/OrnekKent.Helpers.csproj",sdk+"""<ItemGroup><PackageReference Include="OrnekKent.Base" Version="1.2.3"/></ItemGroup></Project>""");
        Write("Helpers/Feature.cs","namespace OrnekKent.Helpers; public static class Feature { public static int Run()=>OrnekKent.Base.OrnekKentMath.Twice(21)+1; }");
        foreach (var project in new[]{first,second})
            Run(lab,"dotnet","pack",project,"-m:1","-o",feed,"-p:UseSharedCompilation=false",
                "-p:RestoreConfigFile="+config,"-p:RestorePackagesPath="+Path.Combine(lab,"private"));
        var solution=Write("src/OrnekKent.slnx","""<Solution><Project Path="App/OrnekKent.App.csproj"/></Solution>""");
        Write("src/NuGet.Config","""<configuration><packageSources><clear/><add key="PrivateName" value="../feed"/></packageSources></configuration>""");
        Write("src/Directory.Packages.props","""<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup><PackageVersion Include="OrnekKent.Helpers" Version="1.2.3"/></ItemGroup></Project>""");
        Write("src/App/OrnekKent.App.csproj",sdk+"""<PropertyGroup><OutputType>Exe</OutputType></PropertyGroup><ItemGroup><PackageReference Include="OrnekKent.Helpers"/></ItemGroup></Project>""");
        Write("src/App/Program.cs","System.Console.WriteLine(OrnekKent.Helpers.Feature.Run());");
        Write("src/Unused/Private.cs","not selected");
        var original=File.ReadAllBytes(solution);
        Assert.Equal(0,await CodeBleach.ProgramRoot.InvokeAsync([solution]));
        var output=Directory.GetDirectories(lab,"CodeBleach-*").Single();
        Assert.False(Directory.Exists(Path.Combine(output,"Unused")));
        Assert.Equal(2,Directory.GetFiles(Path.Combine(output,"_local"),"*.nupkg").Length);
        Assert.Equal(original,File.ReadAllBytes(solution));
        Assert.Equal(1,await CodeBleach.ProgramRoot.InvokeAsync([solution,"-o",output]));
        foreach (var path in Directory.GetFiles(output,"*",SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("OrnekKent",path);
            if (path.EndsWith(".nupkg"))
            {
                using var zip=ZipFile.OpenRead(path);
                foreach (var entry in zip.Entries)
                {
                    Assert.DoesNotContain("OrnekKent",entry.FullName);
                    using var content=entry.Open();
                    using var buffer=new MemoryStream();
                    content.CopyTo(buffer);
                    CheckMarkers(buffer.ToArray());
                }
            }
            else CheckMarkers(File.ReadAllBytes(path));
        }
        var app=Directory.GetFiles(output,"*.slnx").Single();
        Directory.Move(feed,Path.Combine(lab,"source-no-longer-available"));
        Run(output,"dotnet","restore",app,"-m:1","--no-http-cache","--packages",Path.Combine(lab,"clean"),
            "--configfile",Path.Combine(output,"NuGet.Config"));
        Run(output,"dotnet","build",app,"-m:1","--no-restore","-p:UseSharedCompilation=false");
        var exe=Directory.GetFiles(Path.Combine(output,"App/bin/Debug/net10.0"),"*.App.dll").Single();
        Assert.Equal("43",Run(output,"dotnet",exe));
    }

    static void CheckMarkers(byte[] bytes)
    {
        foreach (var marker in new[]{"OrnekKent","FixtureAuthor","PrivateName"})
        foreach (var encoding in new[]{Encoding.UTF8,Encoding.Unicode})
            Assert.True(bytes.AsSpan().IndexOf(encoding.GetBytes(marker))<0,marker);
    }

    [LocalFeedFact]
    public void UnsupportedPackageCannotLeaveAPartialTree()
    {
        var solution=Write("src/OrnekKent.slnx","""<Solution><Project Path="App/App.csproj"/></Solution>""");
        Write("src/App/App.csproj","""<Project><ItemGroup><PackageReference Include="OrnekKent.Native" Version="1.0.0"/></ItemGroup></Project>""");
        var feed=Directory.CreateDirectory(Path.Combine(lab,"feed")).FullName;
        using (var zip=ZipFile.Open(Path.Combine(feed,"OrnekKent.Native.1.0.0.nupkg"),ZipArchiveMode.Create))
        {
            zip.CreateEntry("runtimes/win-x64/native/x.dll");
            using var writer=new StreamWriter(zip.CreateEntry("OrnekKent.Native.nuspec").Open());
            writer.Write("<package><metadata><id>OrnekKent.Native</id><version>1.0.0</version></metadata></package>");
        }
        var destination=Path.Combine(lab,"out");
        Assert.Equal(1,SolutionExport.Run([solution,"--feed",feed,"-o",destination]));
        Assert.False(Directory.Exists(destination));
        Assert.Empty(Directory.GetDirectories(lab,".cb-*"));
    }
}
