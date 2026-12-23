using System.Security.AccessControl;
using System.Security.Principal;
using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void SnapshotReviewIsPrivateAndLeavesReadOnlyOriginalUntouched()
    {
        var original=Path.Combine(Source,"Worker.cs");
        File.WriteAllText(original,"class A {}");
        var hash=Ledger.Hash(File.ReadAllBytes(original));
        new FileInfo(original).IsReadOnly=true;
        var review=Path.Combine(root,"review");
        var edit=new Change("edit","Worker.cs","class B {}"u8.ToArray()) { ExpectedHash=hash };
        LocalSnapshot.Apply(Source,review,[edit],default);

        Assert.Equal("class A {}",File.ReadAllText(original));
        Assert.True(new FileInfo(original).IsReadOnly);
        Assert.Equal("class B {}",File.ReadAllText(Path.Combine(review,"Worker.cs")));
        if (OperatingSystem.IsWindows())
        {
            using var identity=WindowsIdentity.GetCurrent();
            var acl=new DirectoryInfo(review).GetAccessControl(AccessControlSections.Access);
            Assert.True(acl.AreAccessRulesProtected);
            var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier));
            var rule=Assert.IsType<FileSystemAccessRule>(Assert.Single(rules.Cast<AuthorizationRule>()));
            Assert.Equal(identity.User,rule.IdentityReference);
        }
        else
        {
            const UnixFileMode others=UnixFileMode.GroupRead|UnixFileMode.GroupWrite|UnixFileMode.GroupExecute|
                UnixFileMode.OtherRead|UnixFileMode.OtherWrite|UnixFileMode.OtherExecute;
            Assert.Equal((UnixFileMode)0,File.GetUnixFileMode(review)&others);
        }
    }

    [Fact]
    public void SnapshotReviewSkipsPrivateToolStateAndHistoryButKeepsLocalProjectFiles()
    {
        var module=Directory.CreateDirectory(Path.Combine(Source,"Module")).FullName;
        foreach (var name in new[]{".git",".hg",".svn",".codebleach",".tf","$tf1","bin","obj",".vs"})
        {
            var dir=Directory.CreateDirectory(Path.Combine(module,name));
            File.WriteAllText(Path.Combine(dir.FullName,"private.txt"),"local metadata");
        }
        File.WriteAllText(Path.Combine(module,".codebleach-rules.json"),"{}");
        File.WriteAllText(Path.Combine(module,"session.dpapi"),"test payload");
        File.WriteAllText(Path.Combine(module,"appsettings.json"),"{}");
        File.WriteAllBytes(Path.Combine(module,"Image.png"),[1,2]);
        var review=Path.Combine(root,"review");
        LocalSnapshot.Apply(Source,review,[new("add","Module/Worker.cs","class A {}"u8.ToArray())],default);

        var restored=Path.Combine(review,"Module");
        Assert.Empty(Directory.GetDirectories(restored));
        Assert.Equal(3,Directory.GetFiles(restored).Length);
        Assert.Equal("class A {}",File.ReadAllText(Path.Combine(restored,"Worker.cs")));
        Assert.Equal("{}",File.ReadAllText(Path.Combine(restored,"appsettings.json")));
        Assert.Equal(new byte[]{1,2},File.ReadAllBytes(Path.Combine(restored,"Image.png")));
    }

    [Theory]
    [InlineData("../escape.cs")]
    [InlineData("sub/../../escape.cs")]
    [InlineData(".git/escape.cs")]
    [InlineData(".codebleach/escape.cs")]
    [InlineData("folder/escape.cs:copy.cs")]
    [InlineData("folder/../escape.cs")]
    public void SnapshotReviewRejectsUnsafeChangesAtPublication(string path)
    {
        var review=Path.Combine(root,"review");
        Assert.Throws<InvalidDataException>(()=>LocalSnapshot.Apply(Source,review,
            [new("add",path,"class A {}"u8.ToArray())],default));
        Assert.False(Directory.Exists(review));
        Assert.False(File.Exists(Path.Combine(root,"escape.cs")));
        Assert.Empty(Directory.GetDirectories(root,".cb-review-*"));
    }

    [Fact]
    public void SnapshotReviewFailsClosedOnUnexpectedLinkWithoutLeavingStagedSources()
    {
        if (OperatingSystem.IsWindows()) return;
        var original=Path.Combine(Source,"Worker.cs");
        File.WriteAllText(original,"class A {}");
        var outside=Directory.CreateDirectory(Path.Combine(root,"other"));
        File.WriteAllText(Path.Combine(outside.FullName,"sensitive.txt"),"outside");
        Directory.CreateSymbolicLink(Path.Combine(Source,"Linked"),outside.FullName);
        var review=Path.Combine(root,"review");

        Assert.Throws<InvalidDataException>(()=>LocalSnapshot.Apply(Source,review,[],default));
        Assert.False(Directory.Exists(review));
        Assert.Empty(Directory.GetDirectories(root,".cb-review-*"));
        Assert.Equal("outside",File.ReadAllText(Path.Combine(outside.FullName,"sensitive.txt")));
    }

    [Fact]
    public void SnapshotReviewRejectsChangesThatCollideOnWindowsOrDuplicatePaths()
    {
        var first=new Change("add","Worker.cs","class A {}"u8.ToArray());
        var second=new Change("add","worker.cs","class B {}"u8.ToArray());
        var review=Path.Combine(root,"review");
        Assert.Throws<InvalidDataException>(()=>LocalSnapshot.Apply(Source,review,[first,second],default));
        Assert.False(Directory.Exists(review));
        Assert.Empty(Directory.GetDirectories(root,".cb-review-*"));
    }
}
