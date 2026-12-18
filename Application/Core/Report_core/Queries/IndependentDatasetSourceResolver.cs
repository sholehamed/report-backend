using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Metadata-only authoring resolution; never an execution grant.
// The saved identity is server-owned. Do not bind it directly from an HTTP request.
public sealed record IndependentDatasetSourceResolution(IndependentDatasetIdentity Identity,IndependentDatasetTargetCatalog TargetCatalog)
{
    public bool MetadataVerified=>false;
    public bool ExecutionAllowed=>false;
}

public sealed class IndependentDatasetSourceResolver(IApplicationDbContext db,CustomQueryDraftStore store,
    CustomQueryMetadataService metadata,ComposedReportDesignService composedDesigns,ReportFieldPolicy policy,
    ExternalService external,IConfiguration configuration)
{
    private static ServiceExeption Denied()=>new("منابع مجموعه داده‌های مستقل در دسترس نیستند.");
    private static readonly IReadOnlyDictionary<string,string?> EmptyValues=new System.Collections.ObjectModel.ReadOnlyDictionary<string,string?>(
        new Dictionary<string,string?>());

    private async Task<(Guid Role,Guid Organization)> Scope()
    {
        if(!configuration.GetValue<bool>("Report:EnableIndependentDatasetDesigns")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||!await store.CanAuthor())throw Denied();
        var role=policy.Role;
        var org=await external.GetCurrentOrgLocation();
        if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
        return (role.Value,org);
    }

    public Task<IndependentDatasetSourceResolution> Capture(IndependentDatasetManifest manifest,CancellationToken ct=default)
        =>Run(manifest,null,ct);

    public Task<IndependentDatasetSourceResolution> Reopen(IndependentDatasetIdentity saved,CancellationToken ct=default)
    {
        if(saved==null||saved.ContractVersion!=IndependentDatasetContract.Version||
            saved.CatalogGuid==Guid.Empty||saved.Routes==null||saved.Routes.Count>IndependentDatasetContract.MaxDatasets*2)throw Denied();
        return Run(saved.Manifest,saved,ct);
    }

    private async Task<IndependentDatasetSourceResolution> Run(IndependentDatasetManifest manifest,
        IndependentDatasetIdentity? saved,CancellationToken ct)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var scope=await Scope();
            var frozen=IndependentDatasetContract.Freeze(manifest);
            var reserved=frozen.Datasets.Select(d=>d.DatasetGuid).ToHashSet();
            var persisted=new Dictionary<(Guid Dataset,Guid Inner),IndependentDatasetTargetRoute>();
            if(saved!=null)
                foreach(var route in saved.Routes)
                    if(route==null||!persisted.TryAdd((route.DatasetGuid,route.SourceInstanceGuid),route))throw Denied();

            Guid Target(IndependentDatasetReference dataset,Guid inner,Guid revision)
            {
                if(saved!=null)
                {
                    if(!persisted.TryGetValue((dataset.DatasetGuid,inner),out var route)||
                        route.RevisionGuid!=revision)throw Denied();
                    return route.TargetInstanceGuid;
                }
                if(dataset.SourceKind=="query")return dataset.DatasetGuid;
                Guid id;
                do{id=Guid.NewGuid();}while(!reserved.Add(id));
                return id;
            }

            var resolved=new List<ResolvedIndependentDataset>();
            foreach(var dataset in frozen.Datasets)
            {
                token.ThrowIfCancellationRequested();
                if(dataset.SourceKind=="query")
                {
                    if(!configuration.GetValue<bool>("Report:EnableQueryReportDesigns"))throw Denied();
                    var row=await db.QueryReportDesign.AsNoTracking().Include(d=>d.Revision)
                        .SingleOrDefaultAsync(d=>d.GUID==dataset.DesignGuid,token);
                    if(row==null||row.Revision==null||row.RevisionGuid==Guid.Empty)throw Denied();
                    var snapshot=await Query(row.Revision.QueryGuid,row.RevisionGuid,scope.Organization,token);
                    var instance=new ResolvedIndependentSqlInstance(dataset.DesignGuid,
                        Target(dataset,dataset.DesignGuid,snapshot.RevisionGuid),snapshot.RevisionGuid,snapshot.Draft);
                    resolved.Add(new(dataset.DatasetGuid,dataset.SourceKind,dataset.DesignGuid,snapshot.Draft.CatalogGuid,new[]{instance}));
                    continue;
                }

                // Reuse the existing author-scoped immutable composition reader and its persisted identity checks.
                var opened=await composedDesigns.Open(dataset.DesignGuid,token);
                var definition=opened.Definition;
                if(definition.ContractVersion!=1||definition.Left==null||definition.Right==null||
                    definition.Left.InstanceGuid==Guid.Empty||definition.Right.InstanceGuid==Guid.Empty||
                    definition.Left.InstanceGuid==definition.Right.InstanceGuid||
                    definition.Left.Kind is not ("query" or "table")||definition.Right.Kind is not ("query" or "table"))throw Denied();
                var instances=new List<ResolvedIndependentSqlInstance>();
                Guid? catalog=null;
                foreach(var side in new[]{definition.Left,definition.Right})
                {
                    Guid sideCatalog;
                    if(side.Kind=="query")
                    {
                        if(side.TableGuid!=null||side.QueryGuid==null||side.RevisionGuid==null||
                            side.FieldGuids==null||side.FieldGuids.Count!=0)throw Denied();
                        var snapshot=await Query(side.QueryGuid.Value,side.RevisionGuid.Value,scope.Organization,token);
                        sideCatalog=snapshot.Draft.CatalogGuid;
                        instances.Add(new(side.InstanceGuid,Target(dataset,side.InstanceGuid,snapshot.RevisionGuid),
                            snapshot.RevisionGuid,snapshot.Draft,side.InstanceGuid==definition.Left.InstanceGuid?"left":"right"));
                    }
                    else if(side.Kind=="table")
                    {
                        if(side.TableGuid==null||side.TableGuid==Guid.Empty||side.QueryGuid!=null||side.RevisionGuid!=null||
                            side.FieldGuids==null||side.FieldGuids.Count is <1 or >64||
                            side.FieldGuids.Any(id=>id==Guid.Empty)||side.FieldGuids.Distinct().Count()!=side.FieldGuids.Count)throw Denied();
                        var table=await db.Table.AsNoTracking().SingleOrDefaultAsync(t=>t.GUID==side.TableGuid.Value&&!t.IsDelete,token)
                            ??throw Denied();
                        sideCatalog=table.SqlDatabaseGUID;
                        var ids=side.FieldGuids.ToArray();
                        var allowed=await policy.AllowedFields(scope.Role).Where(f=>f.TableGUID==table.GUID&&ids.Contains(f.GUID))
                            .Select(f=>f.GUID).ToListAsync(token);
                        if(allowed.Count!=ids.Length)throw Denied();
                        if(!await db.SqlDatabase.AsNoTracking().AnyAsync(c=>c.GUID==sideCatalog&&!c.IsDelete,token))throw Denied();
                    }
                    else throw Denied();
                    if(sideCatalog==Guid.Empty||(catalog.HasValue&&catalog.Value!=sideCatalog))throw Denied();
                    catalog=sideCatalog;
                }
                resolved.Add(new(dataset.DatasetGuid,dataset.SourceKind,dataset.DesignGuid,catalog??throw Denied(),instances.AsReadOnly()));
            }
            token.ThrowIfCancellationRequested();
            if(await Scope()!=scope)throw Denied();
            var targets=saved==null?IndependentDatasetContract.ResolveTargets(frozen,resolved):
                IndependentDatasetContract.RevalidateIdentity(saved,resolved);
            var identity=new IndependentDatasetIdentity(IndependentDatasetContract.Version,frozen,targets.CatalogGuid,targets.Routes);
            return new(identity,targets);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    private async Task<CustomQueryDraftSnapshot> Query(Guid query,Guid revision,Guid organization,CancellationToken ct)
    {
        // This performs current store ownership, registered source and allowed-field discovery.
        // Exact used-column permission, physical row policy and schema are verified later by the existing live compiler.
        var resolved=await metadata.Resolve(query,revision,EmptyValues,ct);
        if(resolved.Registered.IsDelete||resolved.Organization!=organization||
            resolved.Snapshot.QueryGuid!=query||resolved.Snapshot.RevisionGuid!=revision)throw Denied();
        return resolved.Snapshot;
    }
}
