using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Core.Report_core.Queries;
using Application.Repository;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

public sealed record IndependentRequestExportFile(Stream Content,string ContentType,string FileName,IDisposable Workspace);

public sealed record IndependentQueryPage(Guid ReportGuid,Guid? RevisionGuid,int Page,int PageSize,
    long TotalRows,IReadOnlyList<string> Headers,IReadOnlyList<IReadOnlyList<string?>> Rows);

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

    // A bounded response, not the authoring preview limit. Read the verified
    // stream to completion to count rows and allow its final permission checks.
    public async Task<IndependentQueryPage> Page(Guid reportGuid,Guid? revision,
        IReadOnlyList<ReportParameterInput>? supplied,int page,int pageSize,CancellationToken ct=default)
    {
        if(page<1||pageSize is not (25 or 50 or 100))throw Denied();
        var (request,access)=await Prepare(reportGuid,revision,"xlsx",supplied,ct);
        await access.RequireCurrent(request,IndependentExportAccessOperation.Execute,ct);
        var offset=((long)page-1)*pageSize;
        var rows=new List<IReadOnlyList<string?>>();
        IndependentStreamingDataset? dataset=null;
        long seen=0,chars=0;
        var report=await source.CapturePinned(request,async(info,read,token)=>{
            if(dataset!=null)throw Denied();
            dataset=info;
            var count=await read((row,t)=>{
                t.ThrowIfCancellationRequested();
                if(row.Count!=info.Columns.Count)throw Denied();
                if(seen>=offset&&rows.Count<pageSize)
                {
                    chars+=row.Sum(v=>(long)(v?.Length??0));
                    if(chars>4_000_000)throw Denied();
                    rows.Add(Array.AsReadOnly(row.ToArray()));
                }
                seen++;
                return ValueTask.CompletedTask;
            },token);
            if(count!=seen)throw Denied();
        },ct);
        if(dataset==null)throw Denied();
        // Honor the saved table's column selection and order, if any.
        var table=report.Layout?.Tables.SingleOrDefault(x=>x.Table.DatasetGuid==dataset.DatasetGuid);
        var header=table==null?null:ReportTableLayoutContract.Compile(table.Table,
            new IndependentDatasetSchema(dataset.DatasetGuid,dataset.Columns));
        var ordinals=header==null?Enumerable.Range(0,dataset.Columns.Count).ToArray():
            header.Layout.Columns.Select(c=>c.Field.Ordinal-1).ToArray();
        var labels=header==null?dataset.Columns.Select(c=>c.Label).ToArray():
            Enumerable.Range(0,ordinals.Length).Select(i=>string.Join(" / ",header.HeaderCells
                .Where(h=>h.Column<=i&&i<h.Column+h.ColSpan).OrderBy(h=>h.Row).Select(h=>h.Label))).ToArray();
        var projected=rows.Select(row=>(IReadOnlyList<string?>)Array.AsReadOnly(ordinals.Select(i=>row[i]).ToArray())).ToArray();
        await access.RequireCurrent(request,IndependentExportAccessOperation.Download,ct);
        return new(reportGuid,revision,page,pageSize,seen,labels,projected);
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
