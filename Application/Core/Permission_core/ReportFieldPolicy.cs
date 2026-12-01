using Application.Common.Exceptions;
using Application.Common.Utility.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Security.Claims;

namespace Application.Core.Permission_core;

public sealed class CurrentReportRole(IHttpContextAccessor accessor, IHostEnvironment environment,
    IConfiguration configuration, AuthService auth)
{
    // Explicit temporary compatibility switch. Do not disable in production.
    public bool Enabled => configuration.GetValue("Report:EnforceFieldPermissions", true);

    public Guid? Resolve()
    {
        if (!Enabled) return null;
        var context = accessor.HttpContext;
        if (context == null) throw new ServiceExeption("نقش جاری گزارش مشخص نیست.");
        var principal = context.User;
        if (principal.Identity?.IsAuthenticated == true)
        {
            var gkey = auth.GetUserRoleGkey();
            var roleClaims = principal.FindAll("RoleGUID").Select(c=>c.Value).Distinct().ToArray();
            var membershipClaims = principal.FindAll("RoleGkey").Select(c=>c.Value).Distinct().ToArray();
            if (gkey > 0 && membershipClaims.Length == 1 && long.TryParse(membershipClaims[0],out var activeGkey)
                && activeGkey == gkey && roleClaims.Length == 1 && Guid.TryParse(roleClaims[0],out var role) && role != Guid.Empty)
                return role;
        }
        // Mock fixtures only, opt-in, Development, direct loopback. Never accept arbitrary RoleGUID headers.
        if (environment.IsDevelopment() && configuration.GetValue<bool>("Report:EnableDemoRole")
            && context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip))
        {
            var token = context.Request.Headers.Authorization.ToString();
            if (long.TryParse(context.Request.Headers["UserRole"],out var key))
            {
                var role = ResolveDemo(token,key);
                if (role.HasValue) return role;
            }
        }
        throw new ServiceExeption("شناسه نقش جاری از Identity قابل تشخیص نیست؛ دسترسی گزارش بررسی نشد.");
    }

    public static Guid? ResolveDemo(string authorization,long key)
    {
        var number = (authorization,key) switch
        {
            ("Bearer report-local-demo:demo-admin",101)=>101,
            ("Bearer report-local-demo:demo-admin",102)=>102,
            ("Bearer report-local-demo:demo-admin",103)=>103,
            ("Bearer report-local-demo:demo-designer",20202)=>102,
            ("Bearer report-local-demo:demo-viewer",20303)=>103,
            _=>0
        };
        return number==0 ? null : Guid.Parse($"00000000-0000-4000-8000-{number:D12}");
    }
}

public sealed class ReportFieldPolicy(IApplicationDbContext db, CurrentReportRole current)
{
    public Guid? Role => current.Resolve();
    public IQueryable<Field> AllowedFields(Guid? role)
    {
        var fields = db.Field.AsNoTracking().Where(f=>!f.IsDelete && !f.Table.IsDelete);
        if (!role.HasValue) return fields;
        return fields.Where(f=>db.Permission.Any(p=>p.FieldGuid==f.GUID && p.RoleGuid==role.Value
            && p.OrglocationGUID==Guid.Empty && !p.IsDelete));
    }
    public IQueryable<ReportField> VisibleReportFields(Guid? role) =>
        db.ReportField.Where(r=>AllowedFields(role).Any(f=>f.GUID==r.FieldGUID));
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

    public async Task ValidateReport(Guid reportId,CancellationToken ct)
    {
        var role = Role;
        // Include inactive condition fields; predicates can reveal data even without projecting it.
        var output = await db.ReportField.AsNoTracking().Where(f=>f.ReportGUID==reportId && f.IsActive)
            .Select(f=>new {f.GUID,f.FieldGUID,f.ReportTableGUID}).ToListAsync(ct);
        var conditions = await db.ConditionGroup.AsNoTracking().Where(c=>c.ReportGUID==reportId && !c.IsGroup && c.TargetFieldGUID.HasValue)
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
