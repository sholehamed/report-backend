using System.Diagnostics;
using Application.Core.Report_core.Queries;

namespace Infrastructure.Services;

// A minimized child environment is defense in depth, NOT an OS sandbox.
// A configured launcher must be installed and audited by the administrator.
public static class FontSanitizerProcess
{
    public static ProcessStartInfo Create(string executable,string work,string? launcher,bool requireLauncher)
    {
        if(!Path.IsPathFullyQualified(executable)||!File.Exists(executable)||
            !Path.IsPathFullyQualified(work)||!Directory.Exists(work))
            throw PrintFontBinaryContract.Denied();
        var useLauncher=!string.IsNullOrWhiteSpace(launcher);
        if(requireLauncher&&!useLauncher)throw PrintFontBinaryContract.Denied();
        if(useLauncher&&(!Path.IsPathFullyQualified(launcher!)||!File.Exists(launcher!)))
            throw PrintFontBinaryContract.Denied();
        var start=new ProcessStartInfo{
            FileName=useLauncher?launcher!:executable,WorkingDirectory=work,
            UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true
        };
        // Do not forward connection strings, API credentials, proxy variables,
        // CLR profiler settings, or dynamic-loader overrides from the web host.
        start.Environment.Clear();
        if(OperatingSystem.IsWindows())
        {
            var windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if(string.IsNullOrWhiteSpace(windows)||!Path.IsPathFullyQualified(windows))
                throw PrintFontBinaryContract.Denied();
            start.Environment["SystemRoot"]=windows;
            start.Environment["WINDIR"]=windows;
        }
        else
        {
            start.Environment["LANG"]="C";
            start.Environment["LC_ALL"]="C";
            start.Environment["HOME"]=work;
        }
        start.Environment["TEMP"]=work;
        start.Environment["TMP"]=work;
        start.Environment["TMPDIR"]=work;
        if(useLauncher)start.ArgumentList.Add(executable);
        start.ArgumentList.Add(Path.Combine(work,"input.font"));
        start.ArgumentList.Add(Path.Combine(work,"output.sfnt"));
        return start;
    }
}
