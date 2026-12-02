using Application.Common.Exceptions;
using Application.Repository;

namespace Application.Core.Permission_core;

public sealed class ReportFieldPolicy(IApplicationDbContext db, ExternalService external)
{
    public Guid? Role
    {
        get
        {
            var role = external.GetCurrentRoleGuid();
            if (role == Guid.Empty) throw new ServiceExeption("شناسه نقش جاری معتبر نیست.");
            return role;
        }
    }
    public IQueryable<Field> AllowedFields(Guid? role)
    {
        var fields = db.Field.AsNoTracking().Where(f=>!f.IsDelete && !f.Table.IsDelete);
        if (!role.HasValue || role.Value == Guid.Empty) throw new ServiceExeption("شناسه نقش جاری معتبر نیست.");
        return fields.Where(f=>db.Permission.Any(p=>p.FieldGuid==f.GUID && p.RoleGuid==role.Value
            && p.OrglocationGUID==Guid.Empty && !p.IsDelete));
    }
    public IQueryable<ReportField> VisibleReportFields(Guid? role)
    {
        var allowed=AllowedFields(role);
        return db.ReportField.Where(r=>allowed.Any(f=>f.GUID==r.FieldGUID));
    }
    public async Task RequireSource(Guid tableId,CancellationToken ct)
    {
        if (!await AllowedFields(Role).AnyAsync(f=>f.TableGUID==tableId,ct))
            throw new ServiceExeption("هیچ فیلد مجازی برای این منبع وجود ندارد.");
    }
    public async Task RequireField(Guid fieldId,CancellationToken ct)
    {
        if (!await AllowedFields(Role).AnyAsync(f=>f.GUID==fieldId,ct))
            throw new ServiceExeption("نقش جاری به فیلد انتخاب شده دسترسی ندارد.");
    }
    public async Task RequireReportField(Guid reportId,Guid reportFieldId,CancellationToken ct)
    {
        if (!await VisibleReportFields(Role).AnyAsync(f=>f.ReportGUID==reportId && f.GUID==reportFieldId,ct))
            throw new ServiceExeption("فیلد شرط متعلق به گزارش نیست یا دسترسی ندارد.");
    }

    public async Task ValidateReport(Guid reportId,CancellationToken ct,IReadOnlyCollection<Guid>? outputIds=null,bool legacyConditions=true)
    {
        var role = Role;
        // Include inactive condition fields; predicates can reveal data even without projecting it.
        var outputQuery=db.ReportField.AsNoTracking().Where(f=>f.ReportGUID==reportId);
        var output=await (outputIds==null?outputQuery.Where(f=>f.IsActive):outputQuery.Where(f=>outputIds.Contains(f.GUID)))
            .Select(f=>new {f.GUID,f.FieldGUID,f.ReportTableGUID}).ToListAsync(ct);
        if(outputIds!=null && output.Count!=outputIds.Distinct().Count())throw new ServiceExeption("فیلد مبنای یکی از ستون‌های خروجی وجود ندارد.");
        var conditions = !legacyConditions?new List<Guid>():await db.ConditionGroup.AsNoTracking().Where(c=>c.ReportGUID==reportId && !c.IsGroup && c.TargetFieldGUID.HasValue)
            .Select(c=>c.TargetFieldGUID!.Value).Distinct().ToListAsync(ct);
        var conditionFields = await db.ReportField.AsNoTracking().Where(f=>conditions.Contains(f.GUID) && f.ReportGUID==reportId)
            .Select(f=>new {f.GUID,f.FieldGUID,f.ReportTableGUID}).ToListAsync(ct);
        if (conditionFields.Count!=conditions.Count) throw new ServiceExeption("فیلد شرط متعلق به گزارش نیست.");
        var required = output.Concat(conditionFields).Distinct().ToList();
        var ids = required.Select(f=>f.FieldGUID).Distinct().ToList();
        var permitted = new Dictionary<Guid,Guid>();
        foreach(var chunk in ids.Chunk(500))
        {
            var rows=await AllowedFields(role).Where(f=>chunk.Contains(f.GUID)).Select(f=>new {f.GUID,f.TableGUID}).ToListAsync(ct);
            foreach(var row in rows)permitted[row.GUID]=row.TableGUID;
        }
        ValidateFields(ids,permitted.Keys);
        var root = await db.Report.AsNoTracking().Where(r=>r.GUID==reportId).Select(r=> (Guid?)r.TargetTableGUID).SingleOrDefaultAsync(ct);
        if (!root.HasValue) throw new ServiceExeption("گزارش یافت نشد.");
        var joins = await db.ReportTable.AsNoTracking().Where(t=>t.ReportGUID==reportId).ToDictionaryAsync(t=>t.GUID,t=>t.ParentTableGUID,ct);
        foreach(var f in required)
        {
            var table=permitted[f.FieldGUID];
            if (f.ReportTableGUID is Guid joinId)
            {
                if (!joins.TryGetValue(joinId,out var joined) || joined!=table)
                    throw new ServiceExeption("ارتباط فیلد با منبع گزارش معتبر نیست.");
            }
            else if (table!=root.Value) throw new ServiceExeption("فیلد متعلق به جدول مبنا نیست.");
        }
    }

    public static void ValidateFields(IEnumerable<Guid> required,IEnumerable<Guid> allowed)
    {
        if (!required.ToHashSet().IsSubsetOf(allowed))
            throw new ServiceExeption("نقش جاری به یک یا چند فیلد خروجی یا شرط گزارش دسترسی ندارد. تنظیمات گزارش را بررسی کنید.");
    }
}
