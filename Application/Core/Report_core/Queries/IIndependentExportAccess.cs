namespace Application.Core.Report_core.Queries;

public enum IndependentExportAccessOperation { Publish, Download, Execute }

// Required current authorization boundary, not a stored authorization decision.
// The implementation must re-establish the authenticated user, role, organization,
// report definition/revision, source/field permissions and current feature policies.
// Never use a saved bearer token or fabricate an HttpContext for a background job.
public interface IIndependentExportAccess
{
    Task RequireCurrent(IndependentExportJobRequest request,IndependentExportAccessOperation operation,
        CancellationToken ct=default);
}
