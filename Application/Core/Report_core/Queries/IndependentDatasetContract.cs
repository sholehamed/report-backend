using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// A dataset occurrence is not the saved design itself and is not a SQL join.
// The manifest is the source portion of the future report definition; parameters remain a separate typed document.
public sealed record IndependentDatasetReference(Guid DatasetGuid,string Label,string SourceKind,Guid DesignGuid);
public sealed record IndependentDatasetManifest(int ContractVersion,IReadOnlyList<IndependentDatasetReference> Datasets);

// Internal resolver inputs, never HTTP request DTOs. The caller must independently resolve
// the saved design, its scope/catalog, actual inner instances and pinned revisions before constructing these.
// Composition SQL instance IDs are allocated once by the future persistence layer, not by this pure contract.
public sealed record ResolvedIndependentSqlInstance(Guid SourceInstanceGuid,Guid TargetInstanceGuid,Guid RevisionGuid,CustomQueryDraft Draft);
public sealed record ResolvedIndependentDataset(Guid DatasetGuid,string SourceKind,Guid DesignGuid,Guid CatalogGuid,
    IReadOnlyList<ResolvedIndependentSqlInstance> SqlInstances);
public sealed record IndependentDatasetTargetRoute(Guid DatasetGuid,Guid SourceInstanceGuid,Guid TargetInstanceGuid,Guid RevisionGuid);
public sealed record IndependentDatasetTargetCatalog(Guid CatalogGuid,IReadOnlyList<IndependentDatasetTargetRoute> Routes,
    IReadOnlyList<ReportParameterTarget> Targets);

public static class IndependentDatasetContract
{
    public const int Version=1;
    public const int MaxDatasets=8;
    public const int MaxTargets=200;

    private static ServiceExeption Denied()=>new("تعریف مجموعه داده‌های مستقل معتبر نیست یا با منابع طرح سازگار نیست.");

    public static IndependentDatasetManifest Freeze(IndependentDatasetManifest manifest)
    {
        if(manifest==null||manifest.ContractVersion!=Version||manifest.Datasets==null||
            manifest.Datasets.Count is <1 or >MaxDatasets)throw Denied();
        var ids=new HashSet<Guid>();
        var labels=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var datasets=new List<IndependentDatasetReference>(manifest.Datasets.Count);
        foreach(var dataset in manifest.Datasets)
        {
            if(dataset==null||dataset.DatasetGuid==Guid.Empty||dataset.DesignGuid==Guid.Empty||
                !ids.Add(dataset.DatasetGuid)||dataset.SourceKind is not ("query" or "composition")||
                string.IsNullOrWhiteSpace(dataset.Label))throw Denied();
            var label=dataset.Label.Trim();
            if(label.Length>256||label.Any(char.IsControl)||!labels.Add(label))throw Denied();
            datasets.Add(dataset with{Label=label});
        }
        // Never retain caller-owned arrays/lists. Source references contain immutable scalar values.
        return new(Version,datasets.AsReadOnly());
    }

    // Structural validation and remapping only. This does not grant authorization or execute/verify SQL.
    public static IndependentDatasetTargetCatalog ResolveTargets(IndependentDatasetManifest manifest,
        IReadOnlyList<ResolvedIndependentDataset> resolved)
    {
        var frozen=Freeze(manifest);
        if(resolved==null||resolved.Count!=frozen.Datasets.Count)throw Denied();
        var byDataset=new Dictionary<Guid,ResolvedIndependentDataset>();
        foreach(var source in resolved)
            if(source==null||source.DatasetGuid==Guid.Empty||!byDataset.TryAdd(source.DatasetGuid,source))throw Denied();

        var outerIds=frozen.Datasets.Select(d=>d.DatasetGuid).ToHashSet();
        var targetIds=new HashSet<Guid>();
        var routes=new List<IndependentDatasetTargetRoute>();
        var targets=new List<ReportParameterTarget>();
        Guid? catalog=null;
        foreach(var dataset in frozen.Datasets)
        {
            if(!byDataset.TryGetValue(dataset.DatasetGuid,out var source)||
                source.SourceKind!=dataset.SourceKind||source.DesignGuid!=dataset.DesignGuid||
                source.CatalogGuid==Guid.Empty||(catalog.HasValue&&catalog.Value!=source.CatalogGuid)||
                source.SqlInstances==null)throw Denied();
            catalog=source.CatalogGuid;
            var query=dataset.SourceKind=="query";
            if(query?source.SqlInstances.Count!=1:source.SqlInstances.Count>2)throw Denied();
            var innerIds=new HashSet<Guid>();
            foreach(var instance in source.SqlInstances)
            {
                if(instance==null||instance.SourceInstanceGuid==Guid.Empty||
                    !innerIds.Add(instance.SourceInstanceGuid)||instance.TargetInstanceGuid==Guid.Empty||
                    !targetIds.Add(instance.TargetInstanceGuid)||instance.RevisionGuid==Guid.Empty||
                    instance.Draft==null||instance.Draft.CatalogGuid!=source.CatalogGuid)throw Denied();
                if(query)
                {
                    if(instance.SourceInstanceGuid!=dataset.DesignGuid||instance.TargetInstanceGuid!=dataset.DatasetGuid)throw Denied();
                }
                else if(outerIds.Contains(instance.TargetInstanceGuid))throw Denied();

                // The existing typed SQL target factory rejects structurally invalid saved drafts.
                var local=ReportParameterContract.SqlTargets(instance.TargetInstanceGuid,instance.RevisionGuid,instance.Draft,dataset.Label);
                if(local.Count>MaxTargets-targets.Count)throw Denied();
                routes.Add(new(dataset.DatasetGuid,instance.SourceInstanceGuid,instance.TargetInstanceGuid,instance.RevisionGuid));
                targets.AddRange(local);
            }
        }
        return new(catalog??throw Denied(),routes.AsReadOnly(),targets.AsReadOnly());
    }
}
