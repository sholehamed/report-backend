using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Company integration boundary. An implementation must query current authoritative
// Identity state, not echo the requested owner, read a saved token or trust
// queue metadata. Verify active user, role membership, organization membership
// and permission to perform this export operation. Return null on denial.
public interface IIndependentExportIdentityAuthority
{
    Task<IndependentExportOwner?> ResolveCurrent(IndependentExportOwner requested,
        IndependentExportAccessOperation operation,CancellationToken ct=default);
}

// Immutable identity for one internal operation scope. No ambient/AsyncLocal
// state and no HTTP impersonation. Create a fresh instance per worker claim;
// do not register this as a singleton or reuse it across jobs.
public sealed class IndependentExportExecutionScope:IDisposable
{
    private readonly IndependentExportOwner owner;
    private readonly IIndependentExportIdentityAuthority authority;
    private int closed;

    private IndependentExportExecutionScope(IndependentExportOwner owner,IIndependentExportIdentityAuthority authority)
    {this.owner=owner;this.authority=authority;}

    private static ServiceExeption Denied()=>IndependentExportJobRequest.Denied();

    public IndependentExportOwner Owner
        =>Volatile.Read(ref closed)==0?owner:throw Denied();

    public static async Task<IndependentExportExecutionScope> Open(IndependentExportOwner requested,
        IIndependentExportIdentityAuthority authority,IndependentExportAccessOperation operation,
        CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(requested==null||requested.User==Guid.Empty||requested.Role==Guid.Empty||requested.Organization==Guid.Empty||
            authority==null||!Enum.IsDefined(operation))throw Denied();
        var current=await authority.ResolveCurrent(requested,operation,ct);
        ct.ThrowIfCancellationRequested();
        if(current!=requested)throw Denied();
        return new(requested,authority);
    }

    public async Task RequireCurrent(IndependentExportOwner requested,IndependentExportAccessOperation operation,
        CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(Owner!=requested||!Enum.IsDefined(operation))throw Denied();
        var current=await authority.ResolveCurrent(requested,operation,ct);
        ct.ThrowIfCancellationRequested();
        if(Owner!=requested||current!=requested)throw Denied();
    }

    public void Dispose()=>Interlocked.Exchange(ref closed,1);
}
