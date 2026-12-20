using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Core.Report_core.Queries;
using Application.Repository;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

public sealed record IndependentRequestExportFile(Stream Content,string ContentType,string FileName,IDisposable Workspace);

// Direct output stays inside the authenticated request; no durable job or background identity.
public sealed class IndependentRequestExport(IndependentReportDesignStore reports,
    IndependentReportLayoutStore layouts,IndependentReportStreamingSource source,
    IndependentReportFontPdfService fonts,ReportFieldPolicy policy,ExternalService external,
    IHttpContextAccessor accessor,IConfiguration configuration,ReportPrintFontService? printFonts=null)
{
    private static ServiceExeption Denied()=>new("دریافت خروجی گزارش کوئری معتبر نیست یا در دسترس نیست.");

    private async Task<IndependentExportOwner> Current(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var context=accessor.HttpContext;
        if(context?.User.Identity?.IsAuthenticated!=true)throw Denied();
        var ids=context.User.FindAll("Id").Select(c=>c.Value).Distinct().ToArray();
        if(ids.Length!=1||!Guid.TryParse(ids[0],out var user)||user==Guid.Empty)throw Denied();
        var role=policy.Role;
        var organization=await external.GetCurrentOrgLocation();
        if(!role.HasValue||role.Value==Guid.Empty||organization==Guid.Empty)throw Denied();
        ct.ThrowIfCancellationRequested();
        return new(user,role.Value,organization);
    }

    private sealed class RequestAccess(Func<IndependentExportJobRequest,IndependentExportAccessOperation,CancellationToken,Task> check)
        :IIndependentExportAccess
    {
        public Task RequireCurrent(IndependentExportJobRequest request,IndependentExportAccessOperation operation,
            CancellationToken ct=default)=>check(request,operation,ct);
    }

    private sealed class Workspace:IDisposable
    {
        private readonly DirectoryInfo root=Directory.CreateTempSubdirectory("report-query-export-");
        public string DirectoryFor(string name)=>root.CreateSubdirectory(name).FullName;
        public void Dispose()
        {
            try{root.Delete(true);}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
    }

    private async Task<(IndependentExportJobRequest Request,IIndependentExportAccess Access)> Prepare(Guid reportGuid,Guid? revision,string format,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct)
    {
        if(reportGuid==Guid.Empty||revision==Guid.Empty||format is not ("csv" or "xlsx" or "pdf"))throw Denied();
        var inputs=IndependentExportJobRequest.SnapshotInputs(supplied);
        var owner=await Current(ct);
        var definition=await reports.Open(reportGuid,inputs,ct);
        var datasets=definition.Identity.Manifest.Datasets;
        if(datasets.Count!=1||datasets[0].SourceKind!="query")throw Denied();
        var layout=await layouts.Open(reportGuid,inputs,ct);
        if(definition.Guid!=reportGuid||layout?.RevisionGuid!=revision||await Current(ct)!=owner)throw Denied();
        var request=IndependentExportJobRequest.Freeze(owner,reportGuid,revision,
            IndependentExportDefinitionStamp.Compute(definition,layout),format,Guid.NewGuid(),inputs);
        var access=new RequestAccess((p,operation,token)=>IndependentExportCurrentAccess.RequireAuthorizedDefinition(
            p,operation,reports,layouts,fonts,configuration,async t=>{
                if(await Current(t)!=owner||p.Owner!=owner)throw Denied();
            },token));

        return (request,access);
    }

    public async Task<IndependentRequestExportFile> Download(Guid reportGuid,Guid? revision,string format,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        var (request,access)=await Prepare(reportGuid,revision,format,supplied,ct);
        var workspace=new Workspace();
        Stream? stream=null;
        try
        {
            // Private temporary paths only, retaining the host policies and resource limits.
            var renderConfig=new ConfigurationBuilder().AddConfiguration(configuration)
                .AddInMemoryCollection(new Dictionary<string,string?>
                {
                    ["ReportExport:Jobs:Spool:Root"]=workspace.DirectoryFor("spool"),
                    ["ReportExport:Jobs:Renderer:Root"]=workspace.DirectoryFor("render"),
                    ["ReportExport:Jobs:StreamingPdf:WorkingRoot"]=workspace.DirectoryFor("pdf")
                }).Build();
            using var disposeConfig=renderConfig as IDisposable;
            var storage=new IndependentExportRowSpoolStorage(renderConfig);
            var capture=new IndependentReportSpoolCapture(source,storage,renderConfig);
            var groups=new IndependentExternalGroupEvaluator(new IndependentExportExternalSort(storage,renderConfig),renderConfig);
            var renderer=new IndependentExportStreamingRenderer(capture,new IndependentStreamingCsvArchive(groups,renderConfig),
                new IndependentStreamingExcel(groups,renderConfig,includeIndex:false),
                new IndependentStreamingPdf(new IndependentStreamingPdfChunks(groups,renderConfig),renderConfig),
                fonts,access,renderConfig);
            stream=await renderer.Render(request,ct);
            await access.RequireCurrent(request,IndependentExportAccessOperation.Download,ct);
            var (mime,extension)=format switch
            {
                "csv"=>("application/zip","zip"),
                "xlsx"=>("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","xlsx"),
                _=>("application/pdf","pdf")
            };
            var file=new IndependentRequestExportFile(stream,mime,"report-"+reportGuid.ToString("N")+"."+extension,workspace);
            stream=null;
            return file;
        }
        catch
        {
            try{if(stream!=null)await stream.DisposeAsync();}
            finally{workspace.Dispose();}
            throw;
        }
    }

    // Same pinned report and source checks as the direct binary route. Only
    // presentation data is returned; the current user's browser builds the PDF.
    public async Task<IndependentQueryBrowserPdfData> PdfData(Guid reportGuid,Guid? revision,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        var (request,access)=await Prepare(reportGuid,revision,"pdf",supplied,ct);
        await access.RequireCurrent(request,IndependentExportAccessOperation.Execute,ct);
        using var workspace=new Workspace();
        var renderConfig=new ConfigurationBuilder().AddConfiguration(configuration)
            .AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["ReportExport:Jobs:Spool:Root"]=workspace.DirectoryFor("spool")
            }).Build();
        using var disposeConfig=renderConfig as IDisposable;
        var storage=new IndependentExportRowSpoolStorage(renderConfig);
        var capture=new IndependentReportSpoolCapture(source,storage,renderConfig);
        var groups=new IndependentExternalGroupEvaluator(new IndependentExportExternalSort(storage,renderConfig),renderConfig);
        var producer=new IndependentStreamingPdfChunks(groups,renderConfig);
        IndependentQueryBrowserPdfData data;
        await using(var snapshot=await capture.CapturePinned(request,ct))
        {
            var projection=new IndependentQueryBrowserPdfProjection(snapshot.Report.Name);
            await producer.Produce(snapshot,(part,token)=>{
                projection.Add(part,token);
                return ValueTask.CompletedTask;
            },ct);
            var settings=snapshot.Report.Layout?.PrintSettings;
            var font=settings?.Font is {} reference
                ?await (printFonts??throw Denied()).Preview(reference,ct):null;
            data=projection.Complete(reportGuid,revision,settings,font);
        }
        await access.RequireCurrent(request,IndependentExportAccessOperation.Download,ct);
        ct.ThrowIfCancellationRequested();
        return data;
    }

}
