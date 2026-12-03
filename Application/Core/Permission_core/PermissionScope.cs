using Application.Common.Exceptions;

namespace Application.Core.Permission_core;

public sealed record FieldGrant(Guid FieldGuid, Guid TableGuid);
public sealed record PermissionScopeDto(Guid RoleGuid, Guid SqlDatabaseGuid, IReadOnlyList<FieldGrant> Grants);
public sealed record GetPermissionScopeQuery(Guid RoleGuid, Guid SqlDatabaseGuid) : IRequest<PermissionScopeDto>;
public sealed record ChangePermissionScopeCommand(Guid RoleGuid, Guid SqlDatabaseGuid,
    List<Guid> GrantFieldGuids, List<Guid> RevokeFieldGuids) : IRequest<PermissionScopeDto>;

public static class PermissionDelta
{
    public static (HashSet<Guid> Grant, HashSet<Guid> Revoke) Validate(Guid role, Guid catalog,
        IEnumerable<Guid>? grant, IEnumerable<Guid>? revoke)
    {
        if (role == Guid.Empty || catalog == Guid.Empty || grant == null || revoke == null)
            throw new ServiceExeption("نقش، کاتالوگ و فهرست تغییرات الزامی است.");
        var add = grant.ToHashSet(); var remove = revoke.ToHashSet();
        if (add.Contains(Guid.Empty) || remove.Contains(Guid.Empty) || add.Overlaps(remove) || add.Count + remove.Count > 10000)
            throw new ServiceExeption("فهرست تغییرات دسترسی معتبر نیست.");
        return (add,remove);
    }
    public static void ValidateScope(IEnumerable<Guid> requested, IEnumerable<Guid> available)
    {
        if (!requested.ToHashSet().IsSubsetOf(available))
            throw new ServiceExeption("یک یا چند فیلد متعلق به کاتالوگ انتخابی نیست یا حذف شده است.");
    }
}

public sealed class PermissionScopeReader(IApplicationDbContext db)
{
    // Guid.Empty is the explicit role-wide scope. Organization-specific legacy rows are not modified.
    public IQueryable<Field> Fields(Guid catalog) =>
        from f in db.Field
        join t in db.Table on f.TableGUID equals t.GUID
        where t.SqlDatabaseGUID == catalog && !t.IsDelete && !f.IsDelete
        select f;

    public async Task ValidateCatalog(Guid role,Guid catalog,CancellationToken ct)
    {
        if (role == Guid.Empty || catalog == Guid.Empty ||
            !await db.SqlDatabase.AnyAsync(x=>x.GUID==catalog && !x.IsDelete,ct))
            throw new ServiceExeption("نقش یا کاتالوگ معتبر نیست.");
    }
    public async Task<PermissionScopeDto> Read(Guid role,Guid catalog,CancellationToken ct)
    {
        var grants = await (from p in db.Permission.AsNoTracking()
                            join f in Fields(catalog).AsNoTracking() on p.FieldGuid equals f.GUID
                            where p.RoleGuid == role && p.OrglocationGUID == Guid.Empty && !p.IsDelete
                            select new FieldGrant(f.GUID,f.TableGUID)).Distinct().ToListAsync(ct);
        return new PermissionScopeDto(role,catalog,grants);
    }
}

public sealed class GetPermissionScopeHandler(PermissionScopeReader reader) : IRequestHandler<GetPermissionScopeQuery,PermissionScopeDto>
{
    public async Task<PermissionScopeDto> Handle(GetPermissionScopeQuery request,CancellationToken ct)
    {
        await reader.ValidateCatalog(request.RoleGuid,request.SqlDatabaseGuid,ct);
        return await reader.Read(request.RoleGuid,request.SqlDatabaseGuid,ct);
    }
}

public sealed class ChangePermissionScopeHandler(IApplicationDbContext db, PermissionScopeReader reader,
    Application.Common.Utility.Security.AuthService auth) : IRequestHandler<ChangePermissionScopeCommand,PermissionScopeDto>
{
    public async Task<PermissionScopeDto> Handle(ChangePermissionScopeCommand request,CancellationToken ct)
    {
        var (grant,revoke) = PermissionDelta.Validate(request.RoleGuid,request.SqlDatabaseGuid,request.GrantFieldGuids,request.RevokeFieldGuids);
        await reader.ValidateCatalog(request.RoleGuid,request.SqlDatabaseGuid,ct);
        var ids = grant.Concat(revoke).ToList();
        if (ids.Count == 0) return await reader.Read(request.RoleGuid,request.SqlDatabaseGuid,ct);
        // Bounded chunks also work on installations with a lower SQL parameter limit.
        var valid = new HashSet<Guid>();
        var active = new List<Permission>();
        foreach (var chunk in ids.Chunk(500))
        {
            valid.UnionWith(await reader.Fields(request.SqlDatabaseGuid).Where(f=>chunk.Contains(f.GUID)).Select(f=>f.GUID).ToListAsync(ct));
            active.AddRange(await db.Permission.Where(p=>p.RoleGuid==request.RoleGuid && p.OrglocationGUID==Guid.Empty && !p.IsDelete && chunk.Contains(p.FieldGuid)).ToListAsync(ct));
        }
        PermissionDelta.ValidateScope(ids,valid);
        var now = DateTime.Now;
        var actor = auth.GetUserGUID();
        var ip = auth.GetIpAddress();
        foreach (var p in active.Where(p=>revoke.Contains(p.FieldGuid)))
        {
            p.IsDelete=true;p.Deleted=now;p.DeletedBy=actor;p.DeletedByIP=ip;
            p.LastModified=now;p.LastModifiedBy=actor;p.LastModifiedByIP=ip;
        }
        var already = active.Select(p=>p.FieldGuid).ToHashSet();
        foreach (var id in grant.Where(id=>!already.Contains(id)))
            db.Permission.Add(new Permission {RoleGuid=request.RoleGuid,FieldGuid=id,OrglocationGUID=Guid.Empty,
                Created=now,CreatedBy=actor,CreatedByIP=ip,LastModified=now,LastModifiedBy=actor,LastModifiedByIP=ip});
        await db.SaveChangesAsync(ct);
        return await reader.Read(request.RoleGuid,request.SqlDatabaseGuid,ct);
    }
}
