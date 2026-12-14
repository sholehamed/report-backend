using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentDatasetPreview(Guid DatasetGuid,string Label,
    IReadOnlyList<CustomQueryVerifiedColumn> Columns,IReadOnlyList<IReadOnlyList<string?>> Rows,bool HasMore)
{
    public int PreviewLimit=>100;
}

public sealed record IndependentReportPreview(Guid Guid,string Name,IReadOnlyList<IndependentDatasetPreview> Datasets)
{
    public bool MetadataVerified=>true;
    public int PreviewLimitPerDataset=>100;
    public int TotalPreviewLimit=>800;
}

// Internal author-only preview. Input is a saved report ID and logical parameter values, never SQL or a route map.
public sealed class IndependentReportPreviewService(IndependentReportDesignStore store,
    IndependentDatasetSourceResolver resolver,QueryReportDesignService queryDesigns,
    ComposedReportDesignService composedDesigns,ReportFieldPolicy policy,ExternalService external,IConfiguration configuration,
    ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("پیش‌نمایش مجموعه داده‌های مستقل در دسترس نیست یا ساختار آن تغییر کرده است.");

    public async Task<IndependentReportPreview> Preview(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if(id==Guid.Empty||supplied?.Count>100)throw Denied();
            IReadOnlyList<ReportParameterInput>? inputs=null;
            if(supplied!=null)
            {
                var json=JsonSerializer.Serialize(supplied,Json);
                if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
                inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(json,Json)??throw Denied();
            }
            var role=policy.Role;
            var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();

            // Validate every source, parameter and saved schema before the first data preview.
            var saved=await store.Open(id,inputs,token);
            var source=await resolver.Reopen(saved.Identity,token);
            if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            var bound=await ReportParameterLookupBinding.Bind(source.Identity.CatalogGuid,source.TargetCatalog.Targets,
                saved.Parameters,inputs,org,configuration,lookup,queryLookup,token,
                configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups"));
            var routes=source.TargetCatalog.Routes;
            IReadOnlyDictionary<string,string?> Values(Guid target)
                =>bound.SqlValues.TryGetValue(target,out var values)?values:new Dictionary<string,string?>();
            var results=new List<IndependentDatasetPreview>();
            var totalRows=0;
            foreach(var dataset in source.Identity.Manifest.Datasets)
            {
                token.ThrowIfCancellationRequested();
                if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
                var local=routes.Where(r=>r.DatasetGuid==dataset.DatasetGuid).ToArray();
                var expected=saved.Schemas.Single(s=>s.DatasetGuid==dataset.DatasetGuid);
                IReadOnlyList<CustomQueryVerifiedColumn> columns;
                IReadOnlyList<IReadOnlyList<string?>> rows;
                bool hasMore;
                if(dataset.SourceKind=="query")
                {
                    if(local.Length!=1||local[0].TargetInstanceGuid!=dataset.DatasetGuid)throw Denied();
                    var result=await queryDesigns.Preview(dataset.DesignGuid,Values(local[0].TargetInstanceGuid),token);
                    if(result.Design.Guid!=dataset.DesignGuid||result.Design.RevisionGuid!=local[0].RevisionGuid)throw Denied();
                    columns=result.Design.SelectedOrdinals.Select((n,i)=>result.Design.Columns[n-1] with{Ordinal=i+1}).ToArray();
                    rows=result.Rows;hasMore=result.HasMore;
                }
                else
                {
                    var opened=await composedDesigns.Open(dataset.DesignGuid,token);
                    var definition=opened.Definition;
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
                    var values=new CompositionRuntimeValues(Side(definition.Left),Side(definition.Right));
                    if(used.Count!=local.Length)throw Denied();
                    var result=await composedDesigns.Preview(dataset.DesignGuid,values,token);
                    if(result.Design.Guid!=dataset.DesignGuid||
                        JsonSerializer.Serialize(result.Design.Definition,Json)!=JsonSerializer.Serialize(definition,Json))throw Denied();
                    columns=result.Design.Columns;rows=result.Rows;hasMore=result.HasMore;
                }
                if(!expected.Columns.SequenceEqual(columns)||rows.Count>100||
                    rows.Any(r=>r==null||r.Count!=columns.Count))throw Denied();
                totalRows+=rows.Count;
                if(totalRows>800)throw Denied();
                results.Add(new(dataset.DatasetGuid,dataset.Label,expected.Columns,
                    Array.AsReadOnly(rows.Select(r=>(IReadOnlyList<string?>)Array.AsReadOnly(r.ToArray())).ToArray()),hasMore));
            }
            token.ThrowIfCancellationRequested();
            // The final identity and scope check precedes returning any result; no partial success response.
            var refreshed=await resolver.Reopen(saved.Identity,token);
            if(!refreshed.TargetCatalog.Targets.SequenceEqual(source.TargetCatalog.Targets)||
                policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            token.ThrowIfCancellationRequested();
            return new(saved.Guid,saved.Name,results.AsReadOnly());
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
}
