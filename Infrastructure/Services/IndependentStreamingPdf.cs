using System.Diagnostics;
using System.Globalization;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Internal adapter for an operator-provisioned Poppler installation. Only
// internally generated files in a private working directory may be supplied.
public sealed class IndependentPdfPageMerger
{
    private readonly string? unite,info;
    private readonly bool managed;
    // Managed mode only handles internally rendered PDFs and deliberately has
    // a smaller in-process budget than the native, disk-backed assembly path.
    private const long ManagedMaxBytes=128_000_000L;
    private const int ManagedMaxPages=2000;
    public IndependentPdfPageMerger(IConfiguration configuration,bool allowManagedFallback=false)
    {
        var explicitUnite=configuration["ReportExport:Jobs:StreamingPdf:PdfUnitePath"];
        var explicitInfo=configuration["ReportExport:Jobs:StreamingPdf:PdfInfoPath"];
        // Explicit operator paths remain supported. Never mix one explicit
        // executable with a different bundled distribution.
        if(!string.IsNullOrWhiteSpace(explicitUnite)||!string.IsNullOrWhiteSpace(explicitInfo))
        {
            unite=Executable(explicitUnite,"pdfunite");
            info=Executable(explicitInfo,"pdfinfo");
            return;
        }
        var root=configuration["ReportExport:Pdf:BundleRoot"]??Path.Combine(AppContext.BaseDirectory,"Resources");
        if(allowManagedFallback&&Path.IsPathFullyQualified(root)&&
            !File.Exists(Path.Combine(root,ReportPdfToolsBundle.ManifestName))&&
            !Directory.Exists(Path.Combine(root,ReportPdfToolsBundle.ManifestName)))
        {
            managed=true;
            return;
        }
        try
        {
            var bundle=ReportPdfToolsBundle.Load(root);
            unite=Executable(bundle.PdfUnite,"pdfunite");
            info=Executable(bundle.PdfInfo,"pdfinfo");
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        {throw ReportPdfFailure.ToolsUnavailable();}
    }
    private static string Executable(string? path,string name)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||!File.Exists(path)||
            !string.Equals(Path.GetFileName(path),OperatingSystem.IsWindows()?name+".exe":name,StringComparison.OrdinalIgnoreCase))
            throw ReportPdfFailure.ToolsUnavailable();
        return Path.GetFullPath(path);
    }
    private static async Task<string> Run(string executable,IReadOnlyList<string> args,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process=new Process{StartInfo=new ProcessStartInfo{
            FileName=executable,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8
        }};
        process.StartInfo.Environment["LC_ALL"]="C";
        foreach(var arg in args)process.StartInfo.ArgumentList.Add(arg);
        try{if(!process.Start())throw IndependentExportRowSpoolStorage.Denied();}
        catch(System.ComponentModel.Win32Exception){throw ReportPdfFailure.ToolsUnavailable();}
        // Drain both streams concurrently; retain only bounded stdout, never
        // log report titles or other tool output containing report data.
        async Task<string> ReadOutput()
        {
            var buffer=new char[4096];var text=new StringBuilder();bool overflow=false;
            while(true)
            {
                var n=await process.StandardOutput.ReadAsync(buffer.AsMemory());
                if(n==0)break;
                if(n>65536-text.Length)overflow=true;
                else if(!overflow)text.Append(buffer,0,n);
            }
            if(overflow)throw IndependentExportRowSpoolStorage.Denied();
            return text.ToString();
        }
        var stdout=ReadOutput();
        var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await process.WaitForExitAsync(ct);
            var text=await stdout;await stderr;
            ct.ThrowIfCancellationRequested();
            if(process.ExitCode!=0)throw IndependentExportRowSpoolStorage.Denied();
            return text;
        }
        finally
        {
            if(!process.HasExited)
            {
                try{process.Kill(entireProcessTree:true);}
                catch(InvalidOperationException) when(process.HasExited){}
                await process.WaitForExitAsync();
            }
            // Observe and drain even when cancelled.
            try{await Task.WhenAll(stdout,stderr);}
            catch when(ct.IsCancellationRequested){}
        }
    }
    public async Task<int> Pages(string path,CancellationToken ct=default)
    {
        if(managed)
        {
            ct.ThrowIfCancellationRequested();
            if(new FileInfo(path).Length>ManagedMaxBytes)throw ReportPdfFailure.ManagedLimit();
            try
            {
                using var document=PdfReader.Open(path,PdfDocumentOpenMode.Import);
                ct.ThrowIfCancellationRequested();
                if(document.PageCount>ManagedMaxPages)throw ReportPdfFailure.ManagedLimit();
                if(document.PageCount<1)throw ReportPdfFailure.AssemblyFailed();
                return document.PageCount;
            }
            catch(Exception ex) when(ex is PdfReaderException or IOException or InvalidOperationException or ArgumentException or NotSupportedException)
            {throw ReportPdfFailure.AssemblyFailed();}
        }
        var text=await Run(info!,new[]{path},ct);
        var lines=text.Split('\n').Where(l=>l.StartsWith("Pages:",StringComparison.Ordinal)).ToArray();
        if(lines.Length!=1||!int.TryParse(lines[0].AsSpan(6).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var pages)||pages<1)
            throw IndependentExportRowSpoolStorage.Denied();
        return pages;
    }
    public async Task Merge(string left,string right,string destination,CancellationToken ct=default)
    {
        if(File.Exists(destination))throw IndependentExportRowSpoolStorage.Denied();
        if(managed)
        {
            ct.ThrowIfCancellationRequested();
            if(checked(new FileInfo(left).Length+new FileInfo(right).Length)>ManagedMaxBytes)
                throw ReportPdfFailure.ManagedLimit();
            try
            {
                using var first=PdfReader.Open(left,PdfDocumentOpenMode.Import);
                using var second=PdfReader.Open(right,PdfDocumentOpenMode.Import);
                if(checked(first.PageCount+second.PageCount)>ManagedMaxPages)throw ReportPdfFailure.ManagedLimit();
                using var result=new PdfDocument();
                foreach(var source in new[]{first,second})
                    for(var i=0;i<source.PageCount;i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        result.AddPage(source.Pages[i]);
                    }
                ct.ThrowIfCancellationRequested();
                result.Save(destination);
                ct.ThrowIfCancellationRequested();
                if(new FileInfo(destination).Length>ManagedMaxBytes)throw ReportPdfFailure.ManagedLimit();
            }
            catch(Exception ex) when(ex is PdfReaderException or IOException or InvalidOperationException or ArgumentException or NotSupportedException)
            {throw ReportPdfFailure.AssemblyFailed();}
        }
        else _=await Run(unite!,new[]{left,right,destination},ct);
        ct.ThrowIfCancellationRequested();
        if(!File.Exists(destination))throw IndependentExportRowSpoolStorage.Denied();
    }
}

// Builds a private, provisional PDF. The rendering callback must use the
// authorized, pinned font (e.g. IndependentReportFontPdfService.RenderAsync).
// No public response, publication or authorization decision occurs here.
public sealed class IndependentStreamingPdf(IndependentStreamingPdfChunks chunks,IConfiguration configuration,bool allowManagedFallback=false)
{
    private sealed record Part(string Path,long Bytes,int Pages);

    public async Task Render(IndependentSpooledReport snapshot,Stream destination,
        Func<IndependentPdfDocument,CancellationToken,Task<byte[]>> render,CancellationToken ct=default)
    {
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if(!configuration.GetValue<bool>("ReportExport:Jobs:StreamingPdf:Enabled")||
                !configuration.GetValue<bool>("ReportExport:Jobs:StreamingPdf:AssemblyEnabled"))
                throw IndependentExportRowSpoolStorage.Denied();
        }
        Check();
        var maxPart=configuration.GetValue("ReportExport:Jobs:StreamingPdf:MaxPartBytes",128_000_000L);
        var maxFinal=configuration.GetValue("ReportExport:Jobs:StreamingPdf:MaxFinalBytes",1_000_000_000L);
        var maxWorking=configuration.GetValue("ReportExport:Jobs:StreamingPdf:MaxWorkingBytes",3_000_000_000L);
        var maxPages=configuration.GetValue("ReportExport:Jobs:StreamingPdf:MaxPages",100000);
        var seconds=configuration.GetValue("ReportExport:Jobs:StreamingPdf:AssemblyTimeoutSeconds",1800);
        if(snapshot==null||render==null||destination==null||!destination.CanWrite||!destination.CanSeek||
            destination.Position!=0||destination.Length!=0||maxPart<5||maxPart>1_000_000_000L||
            maxFinal<5||maxFinal>1_000_000_000_000L||maxWorking<maxFinal||maxWorking>1_000_000_000_000L||
            maxPages is <1 or >1000000||seconds is <10 or >3600)
            throw IndependentExportRowSpoolStorage.Denied();
        var root=configuration["ReportExport:Jobs:StreamingPdf:WorkingRoot"];
        if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root))throw IndependentExportRowSpoolStorage.Denied();
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if(root==Path.GetPathRoot(root))throw IndependentExportRowSpoolStorage.Denied();
        // Pre-provision outside web roots, with operator ACL and filesystem quota.
        for(DirectoryInfo? d=new(root);d!=null;d=d.Parent)
        {
            var attr=File.GetAttributes(d.FullName);
            if((attr&FileAttributes.Directory)==0||(attr&FileAttributes.ReparsePoint)!=0)
                throw IndependentExportRowSpoolStorage.Denied();
        }
        var merger=new IndependentPdfPageMerger(configuration,allowManagedFallback);
        var folder=Path.Combine(root,".pdf-"+Guid.NewGuid().ToString("N"));
        if(Directory.Exists(folder))throw IndependentExportRowSpoolStorage.Denied();
        Directory.CreateDirectory(folder);
        var owned=new HashSet<string>();
        var levels=new Part?[32];
        long live=0,produced=0;
        int pages=0;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=budget.Token;
        void Require()
        {
            Check();token.ThrowIfCancellationRequested();
        }
        string Next()
        {
            var path=Path.Combine(folder,Guid.NewGuid().ToString("N")+".pdf");
            if(File.Exists(path)||!owned.Add(path))throw IndependentExportRowSpoolStorage.Denied();
            return path;
        }
        async Task<Part> Inspect(string path,long limit,int? expected=null)
        {
            Require();
            var attr=File.GetAttributes(path);
            if((attr&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)throw IndependentExportRowSpoolStorage.Denied();
            long length;
            await using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,
                FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                length=stream.Length;
                if(length<5||length>limit)throw IndependentExportRowSpoolStorage.Denied();
                var header=new byte[5];await stream.ReadExactlyAsync(header,token);
                if(!header.AsSpan().SequenceEqual("%PDF-"u8))throw IndependentExportRowSpoolStorage.Denied();
            }
            var count=await merger.Pages(path,token);
            if(count>maxPages||(expected.HasValue&&count!=expected.Value))throw IndependentExportRowSpoolStorage.Denied();
            return new(path,length,count);
        }
        void Release(Part part)
        {
            File.Delete(part.Path);owned.Remove(part.Path);live-=part.Bytes;
        }
        async Task<Part> Merge(Part a,Part b)
        {
            Require();
            var sum=checked(a.Pages+b.Pages);
            if(sum>maxPages||maxWorking-live<5)throw IndependentExportRowSpoolStorage.Denied();
            var path=Next();
            // The native process writes to a path. Enforce an operator filesystem
            // quota as well: the exact output length can only be checked afterward.
            await merger.Merge(a.Path,b.Path,path,token);
            var result=await Inspect(path,Math.Min(maxFinal,maxWorking-live),sum);
            live=checked(live+result.Bytes);
            Release(a);Release(b);
            return result;
        }
        try
        {
            var count=await chunks.Produce(snapshot,async(doc,t)=>{
                Require();t.ThrowIfCancellationRequested();
                var bytes=await render(doc,t);
                Require();
                if(bytes==null||bytes.LongLength<5||bytes.LongLength>Math.Min(maxPart,Math.Min(maxFinal,maxWorking-live))||
                    !bytes.AsSpan(0,5).SequenceEqual("%PDF-"u8))throw IndependentExportRowSpoolStorage.Denied();
                var path=Next();
                await using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,
                    FileOptions.Asynchronous|FileOptions.SequentialScan))
                    await file.WriteAsync(bytes.AsMemory(),t);
                var part=await Inspect(path,Math.Min(maxPart,Math.Min(maxFinal,maxWorking-live)));
                live=checked(live+part.Bytes);pages=checked(pages+part.Pages);
                if(pages>maxPages)throw IndependentExportRowSpoolStorage.Denied();
                produced++;
                // Binary carry merge: old range always precedes new range.
                for(var level=0;level<levels.Length;level++)
                {
                    if(levels[level] is not { } older){levels[level]=part;return;}
                    levels[level]=null;
                    part=await Merge(older,part);
                }
                throw IndependentExportRowSpoolStorage.Denied();
            },token);
            if(count!=produced||count<1)throw IndependentExportRowSpoolStorage.Denied();
            Part? final=null;
            for(var level=levels.Length-1;level>=0;level--)
                if(levels[level] is { } part)final=final==null?part:await Merge(final,part);
            Require();
            if(final==null||final.Pages!=pages||final.Bytes>maxFinal||owned.Count!=1)
                throw IndependentExportRowSpoolStorage.Denied();
            await using(var stream=new FileStream(final.Path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
                FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                if(stream.Length!=final.Bytes)throw IndependentExportRowSpoolStorage.Denied();
                await stream.CopyToAsync(destination,65536,token);
            }
            if(destination.Length!=final.Bytes)throw IndependentExportRowSpoolStorage.Denied();
            await destination.FlushAsync(token);Require();destination.Position=0;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested)
        {throw IndependentExportRowSpoolStorage.Denied();}
        finally
        {
            // Only our generated paths, never recursively delete an operator root.
            List<Exception>? errors=null;
            foreach(var path in owned)
                try{File.Delete(path);}catch(Exception ex){(errors??=new()).Add(ex);}
            try{Directory.Delete(folder,false);}catch(Exception ex){(errors??=new()).Add(ex);}
            if(errors!=null)throw new AggregateException(errors);
        }
    }
}
