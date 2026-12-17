using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentStreamingDataset(Guid DatasetGuid,string Label,IReadOnlyList<CustomQueryVerifiedColumn> Columns)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<IndependentExpressionExport>? ExpressionOutputs{get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Calculated{get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? SourceDatasetGuid{get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExpressionScope{get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<IndependentExpressionToneRule>? ToneRules{get;init;}
}
public sealed record IndependentStreamingReport(Guid ReportGuid,string Name,Guid? RevisionGuid,IndependentLayoutDocument? Layout);
public delegate Task<long> IndependentDatasetRead(Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct);

// Internal author-scoped orchestration. Consumers must finish each private
// capture before returning and discard the entire set if this method fails.
public sealed class IndependentReportStreamingSource(IndependentReportDesignStore store,
    IndependentReportLayoutStore layouts,IndependentDatasetSourceResolver resolver,
    QueryReportDesignService queryDesigns,ComposedReportDesignService composedDesigns,
    ReportFieldPolicy policy,ExternalService external,IConfiguration configuration,
    ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("خواندن مجموعه داده‌های گزارش در دسترس نیست یا ساختار آن تغییر کرده است.");
    private static string Encode<T>(T value)=>JsonSerializer.Serialize(value,Json);
    private sealed record Plan(IndependentStreamingDataset Dataset,IndependentDatasetRead Read,Func<CancellationToken,Task> Recheck);

    public Task<IndependentStreamingReport> Capture(Guid id,Guid? expectedRevision,
        IReadOnlyList<ReportParameterInput>? supplied,
        Func<IndependentStreamingDataset,IndependentDatasetRead,CancellationToken,Task> consume,
        CancellationToken ct=default)
        =>CaptureCore(id,expectedRevision,supplied,consume,null,ct);

    // Caller must first establish the actual authorized user context. Verify the
    // role/org and exact definition inside capture, not in a separate preflight
    // that could race with a changed definition.
    public Task<IndependentStreamingReport> CapturePinned(IndependentExportJobRequest request,
        Func<IndependentStreamingDataset,IndependentDatasetRead,CancellationToken,Task> consume,
        CancellationToken ct=default)
        =>request==null?throw Denied():CaptureCore(request.ReportGuid,request.RevisionGuid,
            request.ReadInputs(),consume,request,ct);

    private async Task<IndependentStreamingReport> CaptureCore(Guid id,Guid? expectedRevision,
        IReadOnlyList<ReportParameterInput>? supplied,
        Func<IndependentStreamingDataset,IndependentDatasetRead,CancellationToken,Task> consume,
        IndependentExportJobRequest? request,CancellationToken ct)
    {
        void RequireEnabled()
        {
            if(!configuration.GetValue<bool>("Report:EnableIndependentStreaming")||
                !configuration.GetValue<bool>("Report:EnableIndependentLayoutExport")||
                !configuration.GetValue<bool>("Report:EnableIndependentTableLayouts")||
                !configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))throw Denied();
        }
        RequireEnabled();
        var seconds=configuration.GetValue("ReportExport:Jobs:CaptureTimeoutSeconds",600);
        if(id==Guid.Empty||expectedRevision==Guid.Empty||supplied?.Count>100||consume==null||seconds is <30 or >3600)throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var json=Encode(supplied);
            if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
            var inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(json,Json);
            var role=policy.Role;
            var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty||
                (request!=null&&(request.Owner.Role!=role.Value||request.Owner.Organization!=org)))throw Denied();
            var hasExpressions=false;
            async Task CheckScope()
            {
                RequireEnabled();token.ThrowIfCancellationRequested();
                if(hasExpressions&&!configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))throw Denied();
                if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            }

            var report=await store.Open(id,inputs,token);
            var layout=await layouts.Open(id,inputs,token);
            if(report.Guid!=id||layout?.RevisionGuid!=expectedRevision)throw Denied();
            hasExpressions=layout?.Document.Expressions?.Count>0;
            await CheckScope();
            var reportStamp=Encode(report);var layoutStamp=Encode(layout);
            if(request!=null&&IndependentExportDefinitionStamp.Compute(report,layout)!=request.DefinitionStamp)throw Denied();
            var source=await resolver.Reopen(report.Identity,token);
            var bound=await ReportParameterLookupBinding.Bind(source.Identity.CatalogGuid,source.TargetCatalog.Targets,
                report.Parameters,inputs,org,configuration,lookup,queryLookup,token,
                configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups"));
            IReadOnlyDictionary<string,string?> Values(Guid target)
                =>bound.SqlValues.TryGetValue(target,out var values)?new Dictionary<string,string?>(values):
                    new Dictionary<string,string?>();
            var plans=new List<Plan>();
            foreach(var dataset in source.Identity.Manifest.Datasets)
            {
                await CheckScope();
                var expected=report.Schemas.Single(s=>s.DatasetGuid==dataset.DatasetGuid);
                var info=new IndependentStreamingDataset(dataset.DatasetGuid,dataset.Label,Array.AsReadOnly(expected.Columns.ToArray()));
                var expressions=(layout?.Document.Expressions??Array.Empty<LayoutExpressionProgram>()).Where(p=>p.DatasetGuid==dataset.DatasetGuid)
                    .Select(p=>ReportLayoutExpressionBindingContract.Compile(report,p,token)).ToArray();
                if(expressions.Length>0)
                {
                    var sections=expressions.Select(p=>new IndependentExpressionExport(
                        IndependentExpressionExportPresentation.Section(Guid.NewGuid(),dataset.Label,p.Program.Scope,
                            IndependentExpressionExportPresentation.Columns(p.Program)) with{SourceDatasetGuid=dataset.DatasetGuid,ExpressionScope=p.Program.Scope},
                        (count,replay,sink,t)=>p.RenderStreaming(bound,count,replay,sink,t))).ToArray();
                    info=info with{ExpressionOutputs=Array.AsReadOnly(sections)};
                }
                var local=source.TargetCatalog.Routes.Where(r=>r.DatasetGuid==dataset.DatasetGuid).ToArray();
                if(dataset.SourceKind=="query")
                {
                    if(local.Length!=1||local[0].TargetInstanceGuid!=dataset.DatasetGuid)throw Denied();
                    var values=Values(local[0].TargetInstanceGuid);
                    var design=await queryDesigns.Read(dataset.DesignGuid,values,token);
                    if(design.Guid!=dataset.DesignGuid||design.RevisionGuid!=local[0].RevisionGuid||
                        !expected.Columns.SequenceEqual(design.SelectedOrdinals.Select((n,i)=>design.Columns[n-1] with{Ordinal=i+1})))throw Denied();
                    var stamp=Encode(design);
                    plans.Add(new(info,(sink,t)=>queryDesigns.StreamRows(dataset.DesignGuid,values,sink,t),
                        async t=>{if(Encode(await queryDesigns.Read(dataset.DesignGuid,values,t))!=stamp)throw Denied();}));
                }
                else if(dataset.SourceKind=="composition")
                {
                    var opened=await composedDesigns.Open(dataset.DesignGuid,token);
                    var used=new HashSet<Guid>();
                    IReadOnlyDictionary<string,string?> Side(CompositionSourceDefinition side)
                    {
                        if(side.Kind=="table")
                        {
                            if(local.Any(r=>r.SourceInstanceGuid==side.InstanceGuid))throw Denied();
                            return new Dictionary<string,string?>();
                        }
                        var matches=local.Where(r=>r.SourceInstanceGuid==side.InstanceGuid&&r.RevisionGuid==side.RevisionGuid).ToArray();
                        if(side.Kind!="query"||matches.Length!=1||!used.Add(matches[0].TargetInstanceGuid))throw Denied();
                        return Values(matches[0].TargetInstanceGuid);
                    }
                    var values=new CompositionRuntimeValues(Side(opened.Definition.Left),Side(opened.Definition.Right));
                    if(used.Count!=local.Length)throw Denied();
                    var design=await composedDesigns.Read(dataset.DesignGuid,values,token);
                    if(design.Guid!=dataset.DesignGuid||Encode(design.Definition)!=Encode(opened.Definition)||
                        !expected.Columns.SequenceEqual(design.Columns))throw Denied();
                    var stamp=Encode(design);
                    plans.Add(new(info,(sink,t)=>composedDesigns.StreamRows(dataset.DesignGuid,values,sink,t),
                        async t=>{if(Encode(await composedDesigns.Read(dataset.DesignGuid,values,t))!=stamp)throw Denied();}));
                }
                else throw Denied();
            }

            foreach(var plan in plans)
            {
                await CheckScope();
                await plan.Recheck(token);
                var invoked=0;var completed=false;
                await consume(plan.Dataset,async(sink,t)=>{
                    if(Interlocked.Increment(ref invoked)!=1)throw Denied();
                    using var linked=CancellationTokenSource.CreateLinkedTokenSource(t,token);
                    var count=await plan.Read(sink,linked.Token);
                    completed=true;
                    return count;
                },token);
                if(invoked!=1||!completed)throw Denied();
            }
            // Revalidate all sources, not just the last one, before returning.
            foreach(var plan in plans)await plan.Recheck(token);
            if(Encode(await store.Open(id,inputs,token))!=reportStamp||
                Encode(await layouts.Open(id,inputs,token))!=layoutStamp)throw Denied();
            await CheckScope();
            return new(id,report.Name,layout?.RevisionGuid,layout?.Document);
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
}
