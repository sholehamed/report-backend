namespace Application.Repository;

// Match frontend Shared/Services/mock-identity.data.ts exactly.
// No Identity tables, no seed or production authentication.
public static class DemoIdentityRoles
{
    public sealed record Role(int Code, string Name)
    {
        public Guid Guid => System.Guid.Parse($"00000000-0000-4000-8000-{Code:D12}");
    }
    public static IReadOnlyList<Role> Roles { get; } = Array.AsReadOnly(new[]
    {
        new Role(101,"مدیر گزارش‌ساز"),
        new Role(102,"طراح گزارش"),
        new Role(103,"مشاهده‌کننده گزارش"),
        new Role(104,"کارشناس منابع انسانی"),
        new Role(105,"کارشناس مالی"),
        new Role(106,"کارشناس عملیات"),
        new Role(107,"طراح بدون دسترسی")
    });

    public static Guid? Resolve(string authorization,long key)
    {
        var code = (authorization,key) switch
        {
            ("Bearer report-local-demo:demo-admin", >=101 and <=107) => (int)key,
            ("Bearer report-local-demo:demo-designer",20202)=>102,
            ("Bearer report-local-demo:demo-viewer",20303)=>103,
            ("Bearer report-local-demo:demo-hr",20404)=>104,
            ("Bearer report-local-demo:demo-finance",20505)=>105,
            ("Bearer report-local-demo:demo-operations",20606)=>106,
            ("Bearer report-local-demo:demo-restricted",20707)=>107,
            _=>0
        };
        return Roles.FirstOrDefault(r=>r.Code==code)?.Guid;
    }
}
