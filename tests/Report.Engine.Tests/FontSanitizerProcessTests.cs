using Application.Common.Exceptions;
using Infrastructure.Services;
using Xunit;

namespace Report.Engine.Tests;

public class FontSanitizerProcessTests
{
    [Fact]
    public void ChildEnvironmentAndArgumentsAreExplicit()
    {
        var root=Path.Combine(Path.GetTempPath(),"ots-process-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var executable=Path.Combine(root,"fixture-ots");
            var launcher=Path.Combine(root,"fixture-launcher");
            File.WriteAllText(executable,"fixture");File.WriteAllText(launcher,"fixture");
            var direct=FontSanitizerProcess.Create(executable,root,null,false);
            Assert.Equal(executable,direct.FileName);
            Assert.Equal(root,direct.WorkingDirectory);
            Assert.False(direct.UseShellExecute);
            Assert.True(direct.RedirectStandardOutput);
            Assert.True(direct.RedirectStandardError);
            Assert.Equal(new[]{Path.Combine(root,"input.font"),Path.Combine(root,"output.sfnt")},direct.ArgumentList);
            Assert.Equal(root,direct.Environment["TEMP"]);
            Assert.Equal(root,direct.Environment["TMP"]);
            Assert.Equal(root,direct.Environment["TMPDIR"]);
            var expected=OperatingSystem.IsWindows()
                ?new[]{"SystemRoot","WINDIR","TEMP","TMP","TMPDIR"}
                :new[]{"LANG","LC_ALL","HOME","TEMP","TMP","TMPDIR"};
            Assert.True(expected.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(direct.Environment.Keys));
            var isolated=FontSanitizerProcess.Create(executable,root,launcher,true);
            Assert.Equal(launcher,isolated.FileName);
            Assert.Equal(new[]{executable,Path.Combine(root,"input.font"),Path.Combine(root,"output.sfnt")},isolated.ArgumentList);
            Assert.True(expected.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(isolated.Environment.Keys));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public void RequiredLauncherCannotFallBackToDirectExecution()
    {
        var root=Path.Combine(Path.GetTempPath(),"ots-process-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var executable=Path.Combine(root,"fixture-ots");
            File.WriteAllText(executable,"fixture");
            Assert.Throws<ServiceExeption>(()=>FontSanitizerProcess.Create(executable,root,null,true));
            Assert.Throws<ServiceExeption>(()=>FontSanitizerProcess.Create(executable,root,"relative",false));
            Assert.Throws<ServiceExeption>(()=>FontSanitizerProcess.Create(executable,root,Path.Combine(root,"missing"),true));
            Assert.Throws<ServiceExeption>(()=>FontSanitizerProcess.Create("relative",root,null,false));
        }
        finally{Directory.Delete(root,true);}
    }
}
