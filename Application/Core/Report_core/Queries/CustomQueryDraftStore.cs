using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record CustomQueryDraftSnapshot(Guid QueryGuid,Guid RevisionGuid,int Version,CustomQueryDraft Draft)
{
    public bool ExecutionAllowed=>false;
}

// Authorization is checked on every operation. This service never executes a draft.
public sealed class CustomQueryDraftStore(IApplicationDbContext db,ReportFieldPolicy policy,
    ExternalService external,IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private sealed record Scope(Guid Role,Guid Organization);
    private static ServiceExeption Unavailable()=>new("پیش‌نویس کوئری در دسترس نیست.");

    private async Task<Scope> AuthorScope()
    {
        if(!configuration.GetValue<bool>("Report:EnableCustomQueryDrafts"))
            throw Unavailable();
        var role=policy.Role;
        if(!role.HasValue||!configuration.GetSection("Report:CustomQueryAuthorRoles").GetChildren()
            .Any(c=>Guid.TryParse(c.Value,out var id)&&id==role.Value))
            throw Unavailable();
        var org=await external.GetCurrentOrgLocation();
        if(org==Guid.Empty)throw Unavailable();
        return new(role.Value,org);
    }

    private async Task RequireCatalog(Guid catalog,Scope scope,CancellationToken ct)
    {
        if(catalog==Guid.Empty||!await db.SqlDatabase.AsNoTracking().AnyAsync(c=>c.GUID==catalog,ct)||
            !await policy.AllowedFields(scope.Role).AnyAsync(f=>f.Table.SqlDatabaseGUID==catalog,ct))
            throw Unavailable();
    }

    private async Task<CustomQuerySource> Source(Guid queryGuid,Scope scope,bool tracking,CancellationToken ct)
    {
        var query=tracking?db.CustomQuerySource:db.CustomQuerySource.AsNoTracking();
        var source=await query.SingleOrDefaultAsync(q=>q.GUID==queryGuid&&q.OwnerRoleGuid==scope.Role&&q.OrganizationGuid==scope.Organization,ct)
            ??throw Unavailable();
        await RequireCatalog(source.CatalogGuid,scope,ct);
        return source;
    }

    private static string Document(CustomQueryDraft draft)
    {
        if(!CustomQueryDraftAnalyzer.Analyze(draft).StructurallyValid)
            throw new ServiceExeption("ساختار پیش‌نویس کوئری معتبر نیست.");
        return JsonSerializer.Serialize(draft,Json);
    }

    private static CustomQueryDraftSnapshot Snapshot(CustomQuerySource source,CustomQueryRevision revision)
    {
        CustomQueryDraft? draft;
        try{draft=JsonSerializer.Deserialize<CustomQueryDraft>(revision.DraftJson,Json);}
        catch(JsonException){throw Unavailable();}
        if(draft==null||draft.ContractVersion!=1||draft.CatalogGuid!=source.CatalogGuid)
            throw Unavailable();
        return new(source.GUID,revision.GUID,revision.Version,draft);
    }

    public async Task<bool> CanAuthor()
    {
        try{_=await AuthorScope();return true;}
        catch(ServiceExeption){return false;}
    }

    public async Task<QueryDraftAnalysis> Analyze(CustomQueryDraft draft,CancellationToken ct=default)
    {
        var scope=await AuthorScope();
        if(draft==null)throw Unavailable();
        await RequireCatalog(draft.CatalogGuid,scope,ct);
        return CustomQueryDraftAnalyzer.Analyze(draft);
    }

    private static int Offset(int page)
    {
        if(page<1||page>100000)throw new ServiceExeption("شماره صفحه معتبر نیست.");
        return (page-1)*50;
    }

    public async Task<CustomQueryDraftPage> List(Guid catalogGuid,int page,CancellationToken ct=default)
    {
        var scope=await AuthorScope();
        await RequireCatalog(catalogGuid,scope,ct);
        var offset=Offset(page);
        var rows=await (from source in db.CustomQuerySource.AsNoTracking()
            join revision in db.CustomQueryRevision.AsNoTracking() on new {QueryGuid=source.GUID,Version=source.CurrentVersion}
                equals new {revision.QueryGuid,revision.Version}
            where source.CatalogGuid==catalogGuid&&source.OwnerRoleGuid==scope.Role&&source.OrganizationGuid==scope.Organization
            orderby source.GUID
            select new {source,revision}).Skip(offset).Take(51).ToListAsync(ct);
        var items=rows.Take(50).Select(x=>{
            var snapshot=Snapshot(x.source,x.revision);
            return new CustomQueryDraftItem(snapshot.QueryGuid,snapshot.RevisionGuid,snapshot.Version,
                snapshot.Draft.Title,x.revision.Created);
        }).ToList();
        return new(page,rows.Count>50,items);
    }

    public async Task<CustomQueryDraftPage> History(Guid queryGuid,int page,CancellationToken ct=default)
    {
        var scope=await AuthorScope();
        var source=await Source(queryGuid,scope,false,ct);
        var offset=Offset(page);
        var rows=await db.CustomQueryRevision.AsNoTracking().Where(r=>r.QueryGuid==source.GUID)
            .OrderByDescending(r=>r.Version).Skip(offset).Take(51).ToListAsync(ct);
        var items=rows.Take(50).Select(r=>{
            var snapshot=Snapshot(source,r);
            return new CustomQueryDraftItem(snapshot.QueryGuid,snapshot.RevisionGuid,snapshot.Version,
                snapshot.Draft.Title,r.Created);
        }).ToList();
        return new(page,rows.Count>50,items);
    }

    public async Task<CustomQueryDraftSnapshot> Create(CustomQueryDraft draft,CancellationToken ct=default)
    {
        var scope=await AuthorScope();
        var document=Document(draft);
        await RequireCatalog(draft.CatalogGuid,scope,ct);
        var source=new CustomQuerySource{CatalogGuid=draft.CatalogGuid,OrganizationGuid=scope.Organization,
            OwnerRoleGuid=scope.Role,CurrentVersion=1,Created=DateTime.UtcNow};
        var revision=new CustomQueryRevision{QueryGuid=source.GUID,Version=1,AuthorRoleGuid=scope.Role,
            DraftJson=document,Created=DateTime.UtcNow};
        db.CustomQuerySource.Add(source);db.CustomQueryRevision.Add(revision);
        await Persist(ct);
        return Snapshot(source,revision);
    }

    // Build a pinned single-table dataset from authorized registered fields, never client SQL.
    // The verifier applies the same live metadata, organization and deletion filters as saved queries.
    internal async Task<QueryReportDesignDto> CreateTableDesign(string name,QueryReportTableSelection selection,
        ICustomQueryMetadataVerifier verifier,CancellationToken ct)
    {
        var scope=await AuthorScope();
        if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>256||selection.TableGuid==Guid.Empty||
            selection.FieldGuids==null||selection.FieldGuids.Count is <1 or >64||
            selection.FieldGuids.Any(id=>id==Guid.Empty)||selection.FieldGuids.Distinct().Count()!=selection.FieldGuids.Count)
            throw Unavailable();
        await RequireCatalog(selection.CatalogGuid,scope,ct);
        var catalog=await db.SqlDatabase.AsNoTracking().SingleOrDefaultAsync(c=>c.GUID==selection.CatalogGuid&&!c.IsDelete,ct);
        var registered=await db.Table.AsNoTracking().SingleOrDefaultAsync(t=>t.GUID==selection.TableGuid&&
            t.SqlDatabaseGUID==selection.CatalogGuid&&!t.IsDelete,ct);
        if(catalog==null||registered==null||string.IsNullOrWhiteSpace(catalog.EnName))throw Unavailable();
        var matching=await db.Table.AsNoTracking().Where(t=>t.SqlDatabaseGUID==catalog.GUID&&
            t.Schema==registered.Schema&&t.EnName==registered.EnName).Take(2).ToListAsync(ct);
        if(matching.Count!=1||matching[0].GUID!=registered.GUID)throw Unavailable();
        var allowed=await policy.AllowedFields(scope.Role).Where(f=>f.TableGUID==registered.GUID).ToListAsync(ct);
        var fields=selection.FieldGuids.Select(id=>allowed.SingleOrDefault(f=>f.GUID==id)??throw Unavailable()).ToArray();
        if(fields.Select(f=>f.EnName).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=fields.Length)throw Unavailable();

        var labels=fields.Select((f,i)=>new CustomQueryOutputLabel(i+1,"field"+(i+1),
            SemanticLabels.Title(f.Name,f.EnName,"فیلد "+(i+1)))).ToArray();
        var sql="SELECT "+string.Join(", ",fields.Select((f,i)=>SqlSourceMetadata.Quote(f.EnName)+" AS "+
            SqlSourceMetadata.Quote(labels[i].Name)))+" FROM "+SqlSourceMetadata.Quote(registered.Schema)+"."+SqlSourceMetadata.Quote(registered.EnName);
        var draft=new CustomQueryDraft(1,catalog.GUID,name.Trim(),sql,Array.Empty<CustomQueryParameter>(),labels);
        var document=Document(draft);
        var columns=(await verifier.Verify(draft,catalog.EnName,registered,allowed,scope.Organization,
            new Dictionary<string,string?>(),ct)).ToArray();
        if(columns.Length!=fields.Length||columns.Where((c,i)=>c==null||c.Ordinal!=i+1||c.Label!=labels[i].Label).Any())
            throw Unavailable();
        if(await AuthorScope()!=scope||
            !configuration.GetValue<bool>("Report:EnableIndependentDatasetDesigns")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||
            !configuration.GetValue<bool>("Report:EnableQueryReportDesigns"))throw Unavailable();
        await RequireCatalog(catalog.GUID,scope,ct);
        var ids=selection.FieldGuids.ToArray();
        var refreshed=await policy.AllowedFields(scope.Role).Where(f=>f.TableGUID==registered.GUID&&ids.Contains(f.GUID)).ToListAsync(ct);
        if(refreshed.Count!=fields.Length||fields.Any(f=>!refreshed.Any(r=>r.GUID==f.GUID&&r.EnName==f.EnName)))
            throw Unavailable();
        ct.ThrowIfCancellationRequested();

        // One EF SaveChanges for all three entities: no orphan draft on a failed verification/save.
        var source=new CustomQuerySource{CatalogGuid=catalog.GUID,OrganizationGuid=scope.Organization,
            OwnerRoleGuid=scope.Role,CurrentVersion=1,Created=DateTime.UtcNow};
        var revision=new CustomQueryRevision{QueryGuid=source.GUID,Version=1,AuthorRoleGuid=scope.Role,
            DraftJson=document,Created=DateTime.UtcNow};
        var ordinals=Enumerable.Range(1,columns.Length).ToArray();
        var design=new QueryReportDesign{Name=draft.Title,RevisionGuid=revision.GUID,
            SchemaJson=JsonSerializer.Serialize(columns,Json),SelectedOrdinalsJson=JsonSerializer.Serialize(ordinals,Json),Created=DateTime.UtcNow};
        db.CustomQuerySource.Add(source);db.CustomQueryRevision.Add(revision);db.QueryReportDesign.Add(design);
        await Persist(ct);
        return new(design.GUID,design.Name,source.GUID,revision.GUID,columns,ordinals);
    }

    public async Task<CustomQueryDraftSnapshot> Read(Guid queryGuid,Guid? revisionGuid=null,CancellationToken ct=default)
    {
        var scope=await AuthorScope();
        var source=await Source(queryGuid,scope,false,ct);
        var revisions=db.CustomQueryRevision.AsNoTracking().Where(r=>r.QueryGuid==source.GUID);
        var revision=await (revisionGuid.HasValue?revisions.Where(r=>r.GUID==revisionGuid.Value):
            revisions.Where(r=>r.Version==source.CurrentVersion)).SingleOrDefaultAsync(ct)??throw Unavailable();
        return Snapshot(source,revision);
    }

    public async Task<CustomQueryDraftSnapshot> Save(Guid queryGuid,Guid expectedRevisionGuid,CustomQueryDraft draft,CancellationToken ct=default)
    {
        var scope=await AuthorScope();
        var source=await Source(queryGuid,scope,true,ct);
        if(draft==null||draft.CatalogGuid!=source.CatalogGuid)
            throw new ServiceExeption("تغییر مجموعه اطلاعات پیش‌نویس مجاز نیست.");
        var document=Document(draft);
        var current=await db.CustomQueryRevision.AsNoTracking().SingleOrDefaultAsync(r=>r.QueryGuid==source.GUID&&r.Version==source.CurrentVersion,ct)
            ??throw Unavailable();
        if(current.GUID!=expectedRevisionGuid||source.CurrentVersion==int.MaxValue)
            throw new ServiceExeption("نسخه پیش‌نویس تغییر کرده است؛ بازخوانی کنید.");
        var revision=new CustomQueryRevision{QueryGuid=source.GUID,Version=source.CurrentVersion+1,
            AuthorRoleGuid=scope.Role,DraftJson=document,Created=DateTime.UtcNow};
        source.CurrentVersion=revision.Version;
        db.CustomQueryRevision.Add(revision);
        await Persist(ct);
        return Snapshot(source,revision);
    }

    private async Task Persist(CancellationToken ct)
    {
        try{await db.SaveChangesAsync(ct);}
        catch(DbUpdateConcurrencyException){throw new ServiceExeption("نسخه پیش‌نویس تغییر کرده است؛ بازخوانی کنید.");}
        catch(DbUpdateException){throw new ServiceExeption("ذخیره پیش‌نویس ناموفق بود؛ اطلاعات را بازخوانی کنید.");}
    }
}
