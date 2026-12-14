using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Process-local, bounded storage for immutable source identity only. No inputs or SQL are cached.
// Register as a singleton. An expired/restarted draft must be captured again.
public sealed class IndependentReportDraftRegistry(TimeProvider clock)
{
    internal sealed record Entry(Guid Id,Guid Role,Guid Org,DateTimeOffset ExpiresAt,IndependentDatasetIdentity Identity);
    private readonly object gate=new();
    private readonly Dictionary<Guid,Entry> entries=new();
    private static ServiceExeption Denied()=>new("پیش‌نویس گزارش در دسترس نیست یا منقضی شده است.");
    public const int Capacity=256;
    public const int ScopeCapacity=8;
    public static readonly TimeSpan Lifetime=TimeSpan.FromMinutes(15);

    private void Purge(DateTimeOffset now)
    {
        foreach(var id in entries.Where(p=>p.Value.ExpiresAt<=now).Select(p=>p.Key).ToArray())
            entries.Remove(id);
    }

    internal Entry Capture(Guid role,Guid org,IndependentDatasetIdentity identity)
    {
        if(role==Guid.Empty||org==Guid.Empty||identity==null||identity.ContractVersion!=IndependentDatasetContract.Version||
            identity.CatalogGuid==Guid.Empty||identity.Routes==null||identity.Routes.Count>IndependentDatasetContract.MaxDatasets*2)throw Denied();
        var frozen=identity with{Manifest=IndependentDatasetContract.Freeze(identity.Manifest),
            Routes=Array.AsReadOnly(identity.Routes.ToArray())};
        lock(gate)
        {
            var now=clock.GetUtcNow();
            Purge(now);
            if(entries.Count>=Capacity||entries.Values.Count(e=>e.Role==role&&e.Org==org)>=ScopeCapacity)throw Denied();
            Guid id;
            do{id=Guid.NewGuid();}while(entries.ContainsKey(id));
            var entry=new Entry(id,role,org,now+Lifetime,frozen);
            entries.Add(id,entry);
            return entry;
        }
    }

    internal Entry Read(Guid id,Guid role,Guid org)
    {
        lock(gate)
        {
            Purge(clock.GetUtcNow());
            if(id==Guid.Empty||!entries.TryGetValue(id,out var entry)||entry.Role!=role||entry.Org!=org)throw Denied();
            return entry;
        }
    }

    internal void Discard(Guid id,Guid role,Guid org)
    {
        lock(gate)
        {
            Purge(clock.GetUtcNow());
            if(!entries.TryGetValue(id,out var entry)||entry.Role!=role||entry.Org!=org)throw Denied();
            entries.Remove(id);
        }
    }
}
