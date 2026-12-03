using Application.Common.Exceptions;

namespace Application.Core.ReportCategory_core.Commands;

public static class CategoryHierarchy
{
    public static void Validate(Guid? currentId, Guid? parentId, IReadOnlyDictionary<Guid,Guid?> parents)
    {
        var visited = new HashSet<Guid>();
        if (currentId.HasValue) visited.Add(currentId.Value);
        while (parentId is Guid id)
        {
            if (!visited.Add(id)) throw new ServiceExeption("دسته بندی والد باعث ایجاد چرخه می شود.");
            if (!parents.TryGetValue(id,out parentId)) throw new ServiceExeption("دسته بندی والد معتبر نیست.");
        }
    }
    public static async Task ValidateAsync(IApplicationDbContext db, Guid? currentId, Guid? parentId, CancellationToken ct)
    {
        if (!parentId.HasValue) return;
        var parents = await db.ReportCategory.AsNoTracking().Where(x=>!x.IsDelete).ToDictionaryAsync(x=>x.GUID,x=>x.ParentGuid,ct);
        Validate(currentId,parentId,parents);
    }
}
