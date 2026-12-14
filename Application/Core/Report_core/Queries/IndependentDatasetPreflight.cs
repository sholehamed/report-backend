using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentDatasetSchema(Guid DatasetGuid,IReadOnlyList<CustomQueryVerifiedColumn> Columns);
public sealed record IndependentDatasetPreflightResult(IndependentDatasetIdentity Identity,
    IReadOnlyList<IndependentDatasetSchema> Schemas)
{
    public bool MetadataVerified=>true;
    public bool ExecutionAllowed=>false;
}

// Internal authoring preflight. The identity is server-owned; neither it nor the
// verified schemas may be trusted when obtained from a client.
public sealed class IndependentDatasetPreflight(IndependentDatasetSourceResolver resolver,
    QueryReportDesignService queryDesigns,ComposedReportDesignService composedDesigns,
    ReportFieldPolicy policy,ExternalService external,IConfiguration configuration,
    ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("اعتبارسنجی مجموعه داده‌های مستقل ناموفق بود.");

    public async Task<IndependentDatasetPreflightResult> Verify(IndependentDatasetIdentity identity,
        ReportParameterDocument document,IReadOnlyList<ReportParameterInput>? sampleInputs,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var role=policy.Role;
            var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
            if(document==null||document.ContractVersion!=1||document.Parameters==null||document.Parameters.Count>100||
                sampleInputs?.Count>100)throw Denied();
            // Freeze author definitions and samples before asynchronous resolution.
            var json=JsonSerializer.Serialize(document,Json);
            if(json.Length>1_000_000)throw Denied();
            var frozen=JsonSerializer.Deserialize<ReportParameterDocument>(json,Json)??throw Denied();
            IReadOnlyList<ReportParameterInput>? inputs=null;
            if(sampleInputs!=null)
            {
                var samples=JsonSerializer.Serialize(sampleInputs,Json);
                if(samples.Length>1_000_000)throw Denied();
                inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(samples,Json)??throw Denied();
            }

            var source=await resolver.Reopen(identity,token);
            var bound=await ReportParameterLookupBinding.Bind(source.Identity.CatalogGuid,source.TargetCatalog.Targets,
                frozen,inputs,org,configuration,lookup,queryLookup,token,
                configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups"));
            var routes=source.TargetCatalog.Routes;
            IReadOnlyDictionary<string,string?> Values(Guid target)
                =>bound.SqlValues.TryGetValue(target,out var values)?values:new Dictionary<string,string?>();
            var schemas=new List<IndependentDatasetSchema>();
            foreach(var dataset in source.Identity.Manifest.Datasets)
            {
                token.ThrowIfCancellationRequested();
                var local=routes.Where(r=>r.DatasetGuid==dataset.DatasetGuid).ToArray();
                IReadOnlyList<CustomQueryVerifiedColumn> columns;
                if(dataset.SourceKind=="query")
                {
                    if(local.Length!=1||local[0].TargetInstanceGuid!=dataset.DatasetGuid)throw Denied();
                    var design=await queryDesigns.Read(dataset.DesignGuid,Values(local[0].TargetInstanceGuid),token);
                    if(design.Guid!=dataset.DesignGuid||design.RevisionGuid!=local[0].RevisionGuid)throw Denied();
                    columns=design.SelectedOrdinals.Select((n,i)=>design.Columns[n-1] with{Ordinal=i+1}).ToArray();
                }
                else
                {
                    // Resolve the inner side IDs from the existing author-scoped immutable design,
                    // not from position in the route array or an SQL parameter name.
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
                    var design=await composedDesigns.Read(dataset.DesignGuid,values,token);
                    if(design.Guid!=dataset.DesignGuid||
                        JsonSerializer.Serialize(design.Definition,Json)!=JsonSerializer.Serialize(definition,Json))throw Denied();
                    columns=design.Columns;
                }
                if(columns.Count is <1 or >64||
                    columns.Where((c,i)=>c==null||c.Ordinal!=i+1||string.IsNullOrWhiteSpace(c.Label)).Any())throw Denied();
                schemas.Add(new(dataset.DatasetGuid,Array.AsReadOnly(columns.ToArray())));
            }
            token.ThrowIfCancellationRequested();
            // Recheck identity/source availability, feature flags and scope before returning any result.
            var refreshed=await resolver.Reopen(source.Identity,token);
            if(!refreshed.TargetCatalog.Targets.SequenceEqual(source.TargetCatalog.Targets)||
                policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            token.ThrowIfCancellationRequested();
            return new(refreshed.Identity,schemas.AsReadOnly());
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
}
