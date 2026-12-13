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
