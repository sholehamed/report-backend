using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record CustomQueryVerifiedColumn(int Ordinal,string Label,int SqlType,string SqlTypeName,
    short MaxLength,byte Precision,byte Scale,bool Nullable);
public sealed record CustomQueryVerifiedMetadata(Guid QueryGuid,Guid RevisionGuid,IReadOnlyList<CustomQueryVerifiedColumn> Columns)
{
    public bool MetadataVerified=>true;
    public bool ExecutionAllowed=>false;
}

public sealed record CustomQueryPreviewData(IReadOnlyList<CustomQueryVerifiedColumn> Columns,IReadOnlyList<IReadOnlyList<string?>> Rows,bool HasMore);
public sealed record CustomQueryPreviewResult(Guid QueryGuid,Guid RevisionGuid,IReadOnlyList<CustomQueryVerifiedColumn> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,bool HasMore)
{
    public bool MetadataVerified=>true;
    public int PreviewLimit=>100;
}

// Infrastructure verifies a reconstructed plan against the configured read-only SQL Server.
public interface ICustomQueryMetadataVerifier
{
    Task<IReadOnlyList<CustomQueryVerifiedColumn>> Verify(CustomQueryDraft draft,string catalogName,Table registered,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,CancellationToken ct);
    Task<CustomQueryPreviewData> Preview(CustomQueryDraft draft,string catalogName,Table registered,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,CancellationToken ct);
}

// A caller must pin a saved revision, not supply raw SQL or a connection.
public sealed class CustomQueryMetadataService(IApplicationDbContext db,CustomQueryDraftStore store,
    ReportFieldPolicy policy,ExternalService external,IConfiguration configuration,ICustomQueryMetadataVerifier verifier)
{
    private static ServiceExeption Denied()=>new("تأیید متادیتای کوئری در دسترس نیست.");

    internal sealed record Resolved(CustomQueryDraftSnapshot Snapshot,string Catalog,Table Registered,IReadOnlyCollection<Field> Allowed,Guid Organization);
    internal async Task<Resolved> Resolve(Guid queryGuid,Guid revisionGuid,
        IReadOnlyDictionary<string,string?> values,CancellationToken ct)
    {
        if(!configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            queryGuid==Guid.Empty||revisionGuid==Guid.Empty||values==null)throw Denied();
        var snapshot=await store.Read(queryGuid,revisionGuid,ct);
        var draft=snapshot.Draft;
        var analysis=CustomQueryDraftAnalyzer.Analyze(draft);
        if(!analysis.StructurallyValid||analysis.OutputInspection?.Complete!=true||analysis.References.Count!=1)
            throw Denied();
        var reference=analysis.References[0];
        if(string.IsNullOrWhiteSpace(reference.Schema))throw Denied();
        var role=policy.Role;
        var org=await external.GetCurrentOrgLocation();
        if(org==Guid.Empty)throw Denied();
        var catalog=await db.SqlDatabase.AsNoTracking().SingleOrDefaultAsync(c=>c.GUID==draft.CatalogGuid,ct);
        if(catalog==null||catalog.IsDelete||string.IsNullOrWhiteSpace(catalog.EnName))throw Denied();
        var sources=await db.Table.AsNoTracking().Where(t=>t.SqlDatabaseGUID==catalog.GUID&&
            t.Schema==reference.Schema&&t.EnName==reference.Name).Take(2).ToListAsync(ct);
        if(sources.Count!=1||sources[0].Schema!=reference.Schema||sources[0].EnName!=reference.Name)throw Denied();
        var registered=sources[0];
        var allowed=await policy.AllowedFields(role).Where(f=>f.TableGUID==registered.GUID).ToListAsync(ct);
        if(allowed.Count==0)throw Denied();
        return new(snapshot,catalog.EnName,registered,allowed,org);
    }

    internal Task<IReadOnlyList<CustomQueryVerifiedColumn>> VerifyResolved(Resolved resolved,
        IReadOnlyDictionary<string,string?> values,CancellationToken ct)
        =>verifier.Verify(resolved.Snapshot.Draft,resolved.Catalog,resolved.Registered,resolved.Allowed,resolved.Organization,values,ct);

    public async Task<CustomQueryVerifiedMetadata> Verify(Guid queryGuid,Guid revisionGuid,
        IReadOnlyDictionary<string,string?> values,CancellationToken ct=default)
    {
        var r=await Resolve(queryGuid,revisionGuid,values,ct);
        var columns=await VerifyResolved(r,values,ct);
        return new(queryGuid,revisionGuid,columns);
    }

    public async Task<CustomQueryPreviewResult> Preview(Guid queryGuid,Guid revisionGuid,
        IReadOnlyDictionary<string,string?> values,CancellationToken ct=default)
    {
        if(!configuration.GetValue<bool>("Report:EnableCustomQueryPreview"))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var r=await Resolve(queryGuid,revisionGuid,values,budget.Token);
            var result=await verifier.Preview(r.Snapshot.Draft,r.Catalog,r.Registered,r.Allowed,r.Organization,values,budget.Token);
            return new(queryGuid,revisionGuid,result.Columns,result.Rows,result.HasMore);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}

    }
}
