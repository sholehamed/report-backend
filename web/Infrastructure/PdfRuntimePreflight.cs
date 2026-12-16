using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;

namespace Web.Infrastructure;

// Operator-only command. No endpoint, host/DB initialization, downloads,
// application configuration changes, user reports, or persistent output.
public static class PdfRuntimePreflight
{
    public const string Command="--verify-pdf-runtime";

    public static async Task<int> Run(string[] args,TextWriter output,TextWriter errors)
    {
        if(args.Length<1||args[0]!=Command||
            args.Skip(1).Any(a=>a is not ("--require-tools" or "--no-sandbox"))||
            args.Distinct(StringComparer.Ordinal).Count()!=args.Length)
        {
            await errors.WriteLineAsync("Usage: web --verify-pdf-runtime [--require-tools] [--no-sandbox]");
            return 2;
        }
        var requireTools=args.Contains("--require-tools",StringComparer.Ordinal);
        var sandbox=!args.Contains("--no-sandbox",StringComparer.Ordinal);
        string? work=null;
        var stage="manifest";
        try
        {
            var root=Path.Combine(AppContext.BaseDirectory,"Resources");
            _=ReportPdfBundle.Load(root);
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["ReportExport:Pdf:Enabled"]="true",
                ["ReportExport:Pdf:BundleRoot"]=root,
                ["ReportExport:Pdf:ChromiumSandbox"]=sandbox?"true":"false",
                ["ReportExport:Pdf:RenderTimeoutSeconds"]="60"
            }).Build();
            stage="tools-manifest";
            // Fail early if requested native tools are absent or altered.
            var merger=requireTools?new IndependentPdfPageMerger(config):null;
            stage="render";
            using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var ct=budget.Token;
            var document=new IndependentPdfDocument("گزارش آزمایشی",new[]{
                new IndependentPdfDataset("نمونه",new[]{new IndependentPdfColumn(120,"start")},1,
                    new[]{new IndependentPdfCell(0,0,1,1,"نام")},true,
                    new IReadOnlyList<string?>[]{new string?[]{"سلام، نرم‌افزار ۱۲۳"}},null,1)});
            await using(var renderer=new ChromiumReportPdfRenderer(config))
            {
                var pdf=await renderer.RenderAsync(document,ct);
                if(pdf.Length<1000||!pdf.AsSpan(0,5).SequenceEqual("%PDF-"u8))
                    throw new InvalidDataException("Invalid preflight PDF.");
                if(merger!=null)
                {
                    stage="merge";
                    work=Directory.CreateTempSubdirectory("report-runtime-preflight-").FullName;
                    var left=Path.Combine(work,"first.pdf");
                    var right=Path.Combine(work,"second.pdf");
                    var final=Path.Combine(work,"merged.pdf");
                    await File.WriteAllBytesAsync(left,pdf,ct);
                    await File.WriteAllBytesAsync(right,await renderer.RenderAsync(document,ct),ct);
                    var pages=checked(await merger.Pages(left,ct)+await merger.Pages(right,ct));
                    await merger.Merge(left,right,final,ct);
                    if(await merger.Pages(final,ct)!=pages||new FileInfo(final).Length<1000)
                        throw new InvalidDataException("Invalid merged preflight PDF.");
                    using(var file=File.OpenRead(final))
                    {
                        var signature=new byte[5];await file.ReadExactlyAsync(signature,ct);
                        if(!signature.AsSpan().SequenceEqual("%PDF-"u8))
                            throw new InvalidDataException("Invalid merged signature.");
                    }
                    stage="cleanup";
                    Directory.Delete(work,true);
                    work=null;
                }
            }
            await output.WriteLineAsync("PDF runtime: OK; Chromium=verified; fonts=verified; tools="+
                (requireTools?"verified":"not-requested")+"; sandbox="+(sandbox?"on":"off"));
            return 0;
        }
        catch(Exception)
        {
            // No local paths, command output, config, or stack traces on this
            // operator surface. Stage is a fixed diagnostic identifier.
            await errors.WriteLineAsync("PDF runtime: FAILED; stage="+stage);
            return 1;
        }
        finally
        {
            if(work!=null)
                try{Directory.Delete(work,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
