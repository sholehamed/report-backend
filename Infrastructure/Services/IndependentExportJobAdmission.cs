using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Internal admission boundary. No HTTP endpoints or production registration.
// The metadata repository must use a separate context from pinning.
public sealed class IndependentExportJobAdmission(IndependentExportJobRepository jobs,
    IIndependentExportAuthenticatedCaller caller,IIndependentExportJobPinning pinning,
    IConfiguration configuration)
{
    private static ServiceExeption Denied()=>new("درخواست خروجی گزارش معتبر نیست یا در دسترس نیست.");

    private void RequireEnabled(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!configuration.GetValue<bool>("ReportExport:Jobs:Enabled")||
            !configuration.GetValue<bool>("ReportExport:Jobs:Management:Enabled")||
            !configuration.GetValue<bool>("ReportExport:Jobs:Admission:Enabled"))throw Denied();
    }

    private async Task<IndependentExportOwner> Current(CancellationToken ct)
    {
        RequireEnabled(ct);
        var owner=await caller.Resolve(ct);
        RequireEnabled(ct);
        if(owner==null||owner.User==Guid.Empty||owner.Role==Guid.Empty||owner.Organization==Guid.Empty)
            throw Denied();
        return owner;
    }

    // Only logical parameters, format, an expected saved layout revision and
    // idempotency key come from the client. Never accept identity or a stamp.
    public async Task<IndependentExportJobView> Enqueue(Guid report,Guid? expectedRevision,string format,
        Guid key,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        RequireEnabled(ct);
        if(report==Guid.Empty||expectedRevision==Guid.Empty||key==Guid.Empty||
            format is not ("csv" or "xlsx" or "pdf"))throw Denied();
        var inputs=IndependentExportJobRequest.SnapshotInputs(supplied);
        var owner=await Current(ct);
        var pinned=await pinning.Pin(owner,report,expectedRevision,format,key,inputs,ct);
        // Reject inconsistent output from even a trusted integration boundary.
        if(pinned==null||!pinned.MatchesRetry(IndependentExportJobRequest.Freeze(
            owner,report,expectedRevision,pinned.DefinitionStamp,format,key,inputs)))throw Denied();
        if(await Current(ct)!=owner)throw Denied();
        RequireEnabled(ct);
        // Repository handles transactional capacity and exact retries. No
        // automatic retry with changed inputs or a changed report definition.
        var job=await jobs.Enqueue(pinned,ct);
        return new(job.Id,job.Status.ToString(),job.Revision,job.Request.Format,job.Created,job.Updated,
            job.Status==IndependentExportJobStatus.Succeeded&&job.Artifact!=null);
    }
}
