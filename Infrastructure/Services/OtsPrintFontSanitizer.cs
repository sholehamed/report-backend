using System.Diagnostics;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Internal adapter; not an upload endpoint. The administrator must provision a
// patched OTS executable and OS-level process isolation before enabling uploads.
public sealed class OtsPrintFontSanitizer : IPrintFontSanitizer
{
    private readonly IConfiguration configuration;
    private readonly SemaphoreSlim slots;
    private readonly int maxInput,maxExpanded,timeoutSeconds;
    private readonly string? executable,workRoot,bundleRoot,launcher;

    public OtsPrintFontSanitizer(IConfiguration configuration)
    {
        this.configuration=configuration;
        var section=configuration.GetSection("ReportExport:Fonts:Sanitizer");
        executable=section["ExecutablePath"];
        bundleRoot=section["BundleRoot"]??Path.Combine(AppContext.BaseDirectory,"Resources","FontSanitizer");
        workRoot=section["WorkRoot"];
        launcher=section["IsolationLauncherPath"];
        maxInput=section.GetValue("MaxInputBytes",8_000_000);
        maxExpanded=section.GetValue("MaxExpandedBytes",32_000_000);
        timeoutSeconds=section.GetValue("TimeoutSeconds",20);
        var concurrency=section.GetValue("MaxConcurrent",2);
        if(maxInput is <1024 or >32_000_000||maxExpanded<maxInput||maxExpanded>64_000_000||
            timeoutSeconds is <1 or >120||concurrency is <1 or >8)
            throw new InvalidOperationException("Invalid font sanitizer resource settings.");
        slots=new(concurrency,concurrency);
    }

    public async Task<SanitizedPrintFont> SanitizeAsync(Stream input,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(!configuration.GetValue<bool>("ReportExport:Fonts:Sanitizer:Enabled")||
            string.IsNullOrWhiteSpace(workRoot)||!Path.IsPathFullyQualified(workRoot)||!Directory.Exists(workRoot)||
            (File.GetAttributes(workRoot)&FileAttributes.ReparsePoint)!=0||input==null||!input.CanRead)
            throw PrintFontBinaryContract.Denied();
        if(!await slots.WaitAsync(0,ct))throw PrintFontBinaryContract.Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var token=budget.Token;
        string? work=null;
        try
        {
            var selected=string.IsNullOrWhiteSpace(executable)?FontSanitizerBundle.Load(bundleRoot!):executable;
            if(!Path.IsPathFullyQualified(selected)||!File.Exists(selected))throw PrintFontBinaryContract.Denied();
            token.ThrowIfCancellationRequested();
            using var buffer=new MemoryStream();
            var chunk=new byte[64*1024];
            while(true)
            {
                var read=await input.ReadAsync(chunk.AsMemory(),token);
                if(read==0)break;
                if(buffer.Length+read>maxInput)throw PrintFontBinaryContract.Denied();
                buffer.Write(chunk,0,read);
            }
            var bytes=buffer.ToArray();
            PrintFontBinaryContract.CheckInput(bytes,maxExpanded);
            work=Path.Combine(workRoot,Guid.NewGuid().ToString("N"));
            if(OperatingSystem.IsLinux())Directory.CreateDirectory(work,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            else Directory.CreateDirectory(work);
            var source=Path.Combine(work,"input.font");
            var target=Path.Combine(work,"output.sfnt");
            await File.WriteAllBytesAsync(source,bytes,token);
            token.ThrowIfCancellationRequested();
            var start=FontSanitizerProcess.Create(selected,work,launcher,
                configuration.GetValue<bool>("ReportExport:Fonts:Sanitizer:RequireIsolationLauncher"));
            token.ThrowIfCancellationRequested();
            using var process=new Process{StartInfo=start};
            if(!process.Start())throw PrintFontBinaryContract.Denied();
            // Drain output without retaining attacker-influenced diagnostic text.
            var stdout=process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            try
            {
                await process.WaitForExitAsync(token);
                await Task.WhenAll(stdout,stderr).WaitAsync(token);
            }
            finally
            {
                if(!process.HasExited)
                {
                    try{process.Kill(entireProcessTree:true);}
                    catch(InvalidOperationException){}
                    await process.WaitForExitAsync();
                }
            }
            token.ThrowIfCancellationRequested();
            if(process.ExitCode!=0||!File.Exists(target)||
                (File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)
                throw PrintFontBinaryContract.Denied();
            await using var file=new FileStream(target,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(file.Length<12||file.Length>maxExpanded)throw PrintFontBinaryContract.Denied();
            var output=new byte[(int)file.Length];
            await file.ReadExactlyAsync(output,token);
            if(file.ReadByte()!=-1)throw PrintFontBinaryContract.Denied();
            return PrintFontBinaryContract.ValidateSanitized(output,maxExpanded);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw PrintFontBinaryContract.Denied();}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        {throw PrintFontBinaryContract.Denied();}
        finally
        {
            try{if(work!=null&&Directory.Exists(work))Directory.Delete(work,true);}
            finally{slots.Release();}
        }
    }
}
