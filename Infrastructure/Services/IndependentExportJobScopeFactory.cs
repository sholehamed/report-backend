using Application.Common.Utility.Security;
using Application.Core.Permission_core;
using Application.Core.Report_core.Queries;
using Application.Repository;
using Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Services;

// A claim owns its entire data dependency graph. Factory implementations must
// never share the worker's metadata DbContext, identity or a prior job's scope.
public interface IIndependentExportJobScope:IAsyncDisposable
{
    IIndependentExportAccess Access{get;}
    IIndependentExportRenderer Renderer{get;}
}

public interface IIndependentExportJobScopeFactory
{
    Task<IIndependentExportJobScope> Open(IndependentExportJobRequest request,CancellationToken ct=default);
}

// Server-side pinning boundary; the supplied revision is an optimistic client
// expectation, never a trusted definition stamp.
public interface IIndependentExportJobPinning
{
    Task<IndependentExportJobRequest> Pin(IndependentExportOwner owner,Guid report,Guid? expectedRevision,
        string format,Guid key,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default);
}

// No DI registration or hosted activation yet. Supply non-request DbContext
// options and the actual company authority. All report operations here are
// read-only; never use the data context to mutate audit/business records.
// Shared font/browser services are externally owned, not disposed per claim.
public sealed class IndependentExportJobScopeFactory(DbContextOptions<ApplicationDbContext> dataOptions,
    IIndependentExportIdentityAuthority authority,IHostEnvironment environment,IConfiguration configuration,
    IIndependentPrintFontRegistry registry,IPrintFontSanitizer sanitizer,ICustomPrintFontStorage fontStorage,
    IIndependentReportPdfRenderer pdfRenderer):IIndependentExportJobScopeFactory,IIndependentExportJobPinning
{
    private sealed class NoHttpContext:IHttpContextAccessor
    {
        public HttpContext? HttpContext
        {
            get=>null;
            set{if(value!=null)throw IndependentExportRowSpoolStorage.Denied();}
        }
    }

    private sealed class Scope(ApplicationDbContext db,IndependentExportExecutionScope identity,
        IIndependentExportAccess? access,IIndependentExportRenderer? renderer,
        IndependentReportDesignStore reports,IndependentReportLayoutStore layouts,
        IndependentPivotExportService? pivot=null):IIndependentExportJobScope
    {
        private int disposed;
        private void RequireOpen()
        {
            if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(Scope));
        }
        public IIndependentExportAccess Access{get{RequireOpen();return access??throw IndependentExportRowSpoolStorage.Denied();}}
        public IIndependentExportRenderer Renderer{get{RequireOpen();return renderer??throw IndependentExportRowSpoolStorage.Denied();}}
        public async Task<IndependentExportJobRequest> Pin(Guid report,Guid? expectedRevision,string format,
            Guid key,IReadOnlyList<ReportParameterInput> inputs,CancellationToken ct)
        {
            RequireOpen();
            var definition=await reports.Open(report,inputs,ct);
            var layout=await layouts.Open(report,inputs,ct);
            if(definition.Guid!=report||layout?.RevisionGuid!=expectedRevision)
                throw IndependentExportRowSpoolStorage.Denied();
            var request=IndependentExportJobRequest.Freeze(identity.Owner,report,layout?.RevisionGuid,
                IndependentExportDefinitionStamp.Compute(definition,layout),format,key,inputs);
            // Re-read and reauthorize the pinned definition, inputs and layout.
            await Access.RequireCurrent(request,IndependentExportAccessOperation.Execute,ct);
            return request;
        }

        public Task<IndependentPivotDownload> RenderPivot(Guid report,Guid revision,Guid dataset,string format,
            IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct)
        {
            RequireOpen();
            return (pivot??throw IndependentExportRowSpoolStorage.Denied()).Render(report,revision,dataset,format,supplied,ct);
        }

        public async ValueTask DisposeAsync()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            try{identity.Dispose();}
            finally{await db.DisposeAsync();}
        }
    }

    public async Task<IIndependentExportJobScope> Open(IndependentExportJobRequest request,CancellationToken ct=default)
    {
        if(request==null)throw IndependentExportRowSpoolStorage.Denied();
        return await OpenOwner(request.Owner,ct);
    }

    public async Task<IndependentExportJobRequest> Pin(IndependentExportOwner owner,Guid report,Guid? expectedRevision,
        string format,Guid key,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(report==Guid.Empty||expectedRevision==Guid.Empty||key==Guid.Empty||
            format is not ("csv" or "xlsx" or "pdf"))throw IndependentExportRowSpoolStorage.Denied();
        var inputs=IndependentExportJobRequest.SnapshotInputs(supplied);
        await using var scope=await OpenOwner(owner,ct);
        return await scope.Pin(report,expectedRevision,format,key,inputs,ct);
    }

    public async Task<IndependentPivotDownload> RenderPivot(IndependentExportOwner owner,Guid report,Guid revision,Guid dataset,
        string format,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var inputs=supplied==null?null:IndependentExportJobRequest.SnapshotInputs(supplied);
        await using var scope=await OpenOwner(owner,ct,true);
        return await scope.RenderPivot(report,revision,dataset,format,inputs,ct);
    }

    private async Task<Scope> OpenOwner(IndependentExportOwner owner,CancellationToken ct,bool pivot=false)
    {
        ct.ThrowIfCancellationRequested();
        if((pivot?!IndependentPivotExportService.Enabled(configuration):
            !configuration.GetValue<bool>("ReportExport:Jobs:Enabled")||
            !configuration.GetValue<bool>("ReportExport:Jobs:Renderer:Enabled"))||
            dataOptions==null||authority==null||registry==null||sanitizer==null||fontStorage==null||pdfRenderer==null)
            throw IndependentExportRowSpoolStorage.Denied();

        var identity=await IndependentExportExecutionScope.Open(owner,authority,
            IndependentExportAccessOperation.Execute,ct);
        ApplicationDbContext? db=null;
        try
        {
            ct.ThrowIfCancellationRequested();
            var accessor=new NoHttpContext();
            // Always construct a fresh instance; never resolve an existing
            // request/metadata context from an ambient service provider.
            db=new ApplicationDbContext(dataOptions,new AuthService(accessor));
            var external=new ExternalService(accessor,environment,configuration,identity);
            var policy=new ReportFieldPolicy(db,external);
            var verifier=new CustomQueryMetadataVerifier(configuration,new CatalogQueryConnectionResolver(db,configuration,environment));
            var drafts=new CustomQueryDraftStore(db,policy,external,configuration);
            var metadata=new CustomQueryMetadataService(db,drafts,policy,external,configuration,verifier);
            var designs=new QueryReportDesignService(db,metadata,configuration);
            var composition=new CustomQueryCompositionService(db,drafts,policy,external,configuration,verifier);
            var composed=new ComposedReportDesignService(db,composition,drafts,policy,external,configuration);
            var lookup=new ReportParameterTableLookup(db,policy,external,drafts,configuration,verifier);
            var queryLookup=new ReportParameterQueryLookup(metadata,configuration,verifier);
            var resolver=new IndependentDatasetSourceResolver(db,drafts,metadata,composed,policy,external,configuration);
            var preflight=new IndependentDatasetPreflight(resolver,designs,composed,policy,external,configuration,lookup,queryLookup);
            var reports=new IndependentReportDesignStore(db,preflight,drafts,policy,external,configuration);
            var fonts=new IndependentReportFontPdfService(registry,
                new CustomPrintFontService(policy,external,configuration,sanitizer,fontStorage),pdfRenderer);
            var layouts=new IndependentReportLayoutStore(db,reports,policy,external,configuration,fonts);
            if(pivot)
            {
                ct.ThrowIfCancellationRequested();
                if(!IndependentPivotExportService.Enabled(configuration))throw IndependentExportRowSpoolStorage.Denied();
                var previews=new IndependentReportPreviewService(reports,resolver,designs,composed,policy,external,configuration,lookup,queryLookup);
                var runtime=new IndependentReportLayoutRuntime(layouts,previews,policy,external,configuration);
                return new Scope(db,identity,null,null,reports,layouts,
                    new IndependentPivotExportService(identity,external,layouts,runtime,fonts,configuration));
            }
            var access=new IndependentExportCurrentAccess(identity,external,reports,layouts,fonts,configuration);
            var source=new IndependentReportStreamingSource(reports,layouts,resolver,designs,composed,policy,
                external,configuration,lookup,queryLookup);
            var storage=new IndependentExportRowSpoolStorage(configuration);
            var capture=new IndependentReportSpoolCapture(source,storage,configuration);
            var groups=new IndependentExternalGroupEvaluator(new IndependentExportExternalSort(storage,configuration),configuration);
            var renderer=new IndependentExportStreamingRenderer(capture,new IndependentStreamingCsvArchive(groups,configuration),
                new IndependentStreamingExcel(groups,configuration),
                new IndependentStreamingPdf(new IndependentStreamingPdfChunks(groups,configuration),configuration),fonts,access,configuration);
            ct.ThrowIfCancellationRequested();
            if(!configuration.GetValue<bool>("ReportExport:Jobs:Enabled")||
                !configuration.GetValue<bool>("ReportExport:Jobs:Renderer:Enabled"))throw IndependentExportRowSpoolStorage.Denied();
            return new Scope(db,identity,access,renderer,reports,layouts);
        }
        catch
        {
            identity.Dispose();
            if(db!=null)await db.DisposeAsync();
            throw;
        }
    }
}
