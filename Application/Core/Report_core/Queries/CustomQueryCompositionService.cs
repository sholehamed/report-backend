using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Only semantic identifiers are accepted at the application boundary.
// Query output ordinals refer to the exact pinned revision; table ordinals refer to FieldGuids order.
public sealed record CompositionSourceRef(Guid InstanceGuid,string Kind,Guid? TableGuid,Guid? QueryGuid,Guid? RevisionGuid,
    IReadOnlyList<Guid> FieldGuids,IReadOnlyDictionary<string,string?> Values);
public sealed record CompositionPreviewRequest(CompositionSourceRef Left,CompositionSourceRef Right,string JoinKind,
    IReadOnlyList<DatasetJoinKey> Keys,IReadOnlyList<DatasetColumnRef> Projection);
public sealed record ResolvedCompositionSource(Guid InstanceGuid,Table Registered,IReadOnlyCollection<Field> Allowed,
    CustomQueryDraft? Draft,IReadOnlyList<Guid> FieldGuids,IReadOnlyDictionary<string,string?> Values);
public sealed record CompositionPreviewResult(IReadOnlyList<CustomQueryVerifiedColumn> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,bool HasMore)
{
    public bool MetadataVerified=>true;
    public int PreviewLimit=>100;
}

public sealed record CompositionSourceDescription(Guid InstanceGuid,IReadOnlyList<CustomQueryVerifiedColumn> Columns)
{
    public bool MetadataVerified=>true;
}
public interface ICustomQueryCompositionVerifier
{
    Task<IReadOnlyList<CustomQueryVerifiedColumn>> DescribeSource(string catalogName,ResolvedCompositionSource source,
        Guid organization,CancellationToken ct);
    Task<CustomQueryPreviewData> PreviewComposition(string catalogName,ResolvedCompositionSource left,
        ResolvedCompositionSource right,string joinKind,IReadOnlyList<DatasetJoinKey> keys,
        IReadOnlyList<DatasetColumnRef> projection,Guid organization,CancellationToken ct,bool preview=true,
        IReadOnlyList<CustomQueryVerifiedColumn>? expectedSchema=null);
}

// No public endpoint in this phase. The server resolves all catalog/source metadata and grants.
public sealed class CustomQueryCompositionService(IApplicationDbContext db,CustomQueryDraftStore store,
    ReportFieldPolicy policy,ExternalService external,IConfiguration configuration,ICustomQueryCompositionVerifier verifier)
{
    private static ServiceExeption Denied()=>new("پیش‌نمایش ترکیبی منابع در دسترس نیست.");

    private async Task<ResolvedCompositionSource> Resolve(CompositionSourceRef source,Guid role,CancellationToken ct)
    {
        if(source==null||source.InstanceGuid==Guid.Empty||source.FieldGuids==null||source.Values==null)throw Denied();
        Table registered;
        CustomQueryDraft? draft=null;
        if(source.Kind=="query")
        {
            if(source.TableGuid!=null||source.QueryGuid==null||source.QueryGuid==Guid.Empty||
                source.RevisionGuid==null||source.RevisionGuid==Guid.Empty||source.FieldGuids.Count!=0)throw Denied();
            var snapshot=await store.Read(source.QueryGuid.Value,source.RevisionGuid.Value,ct);
            draft=snapshot.Draft;
            var analysis=CustomQueryDraftAnalyzer.Analyze(draft);
            if(!analysis.StructurallyValid||analysis.OutputInspection?.Complete!=true||analysis.References.Count!=1)throw Denied();
            var reference=analysis.References[0];
            if(string.IsNullOrWhiteSpace(reference.Schema))throw Denied();
            var tables=await db.Table.AsNoTracking().Where(t=>t.SqlDatabaseGUID==draft.CatalogGuid&&
                t.Schema==reference.Schema&&t.EnName==reference.Name).Take(2).ToListAsync(ct);
            if(tables.Count!=1||tables[0].Schema!=reference.Schema||tables[0].EnName!=reference.Name)throw Denied();
            registered=tables[0];
        }
        else if(source.Kind=="table")
        {
            if(source.QueryGuid!=null||source.RevisionGuid!=null||source.TableGuid==null||source.TableGuid==Guid.Empty||
                source.Values.Count!=0||source.FieldGuids.Count is <1 or >64||
                source.FieldGuids.Distinct().Count()!=source.FieldGuids.Count)throw Denied();
            registered=await db.Table.AsNoTracking().SingleOrDefaultAsync(t=>t.GUID==source.TableGuid.Value,ct)??throw Denied();
        }
        else throw Denied();
        if(registered.IsDelete||registered.SqlDatabaseGUID==Guid.Empty)throw Denied();
        var allowed=await policy.AllowedFields(role).Where(f=>f.TableGUID==registered.GUID).ToListAsync(ct);
        if(allowed.Count==0||source.FieldGuids.Any(id=>id==Guid.Empty||!allowed.Any(f=>f.GUID==id)))throw Denied();
        return new(source.InstanceGuid,registered,allowed,draft,source.FieldGuids.ToArray(),
            new Dictionary<string,string?>(source.Values));
    }

    public async Task<CompositionSourceDescription> Inspect(CompositionSourceRef source,CancellationToken ct=default)
    {
        if(!configuration.GetValue<bool>("Report:EnableComposedQueryPreview")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||!await store.CanAuthor())throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var role=policy.Role;var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||org==Guid.Empty)throw Denied();
            var resolved=await Resolve(source,role.Value,budget.Token);
            var catalog=await db.SqlDatabase.AsNoTracking().SingleOrDefaultAsync(c=>c.GUID==resolved.Registered.SqlDatabaseGUID,budget.Token);
            if(catalog==null||catalog.IsDelete||string.IsNullOrWhiteSpace(catalog.EnName))throw Denied();
            var columns=await verifier.DescribeSource(catalog.EnName,resolved,org,budget.Token);
            return new(resolved.InstanceGuid,columns);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public Task<CompositionPreviewResult> Preview(CompositionPreviewRequest request,CancellationToken ct=default,
        IReadOnlyList<CustomQueryVerifiedColumn>? expectedSchema=null)
        =>Run(request,true,expectedSchema,ct);

    public async Task<IReadOnlyList<CustomQueryVerifiedColumn>> Verify(CompositionPreviewRequest request,CancellationToken ct=default)
        =>(await Run(request,false,null,ct)).Columns;

    private async Task<CompositionPreviewResult> Run(CompositionPreviewRequest request,bool preview,
        IReadOnlyList<CustomQueryVerifiedColumn>? expectedSchema,CancellationToken ct)
    {
        if(!configuration.GetValue<bool>("Report:EnableComposedQueryPreview")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||
            request==null||request.Left==null||request.Right==null||
            request.Left.InstanceGuid==request.Right.InstanceGuid||
            (request.Left.Kind!="query"&&request.Right.Kind!="query")||
            request.JoinKind is not ("inner" or "left")||request.Keys==null||request.Keys.Count is <1 or >8||
            request.Projection==null||request.Projection.Count is <1 or >64)throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            if(!await store.CanAuthor())throw Denied();
            var role=policy.Role;
            var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||org==Guid.Empty)throw Denied();
            var left=await Resolve(request.Left,role.Value,budget.Token);
            var right=await Resolve(request.Right,role.Value,budget.Token);
            if(left.Registered.SqlDatabaseGUID!=right.Registered.SqlDatabaseGUID)throw Denied();
            var catalog=await db.SqlDatabase.AsNoTracking().SingleOrDefaultAsync(c=>c.GUID==left.Registered.SqlDatabaseGUID,budget.Token);
            if(catalog==null||catalog.IsDelete||string.IsNullOrWhiteSpace(catalog.EnName))throw Denied();
            var result=await verifier.PreviewComposition(catalog.EnName,left,right,request.JoinKind,request.Keys,
                request.Projection,org,budget.Token,preview,expectedSchema);
            return new(result.Columns,result.Rows,result.HasMore);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
}
