using System.Security.Cryptography;
using System.Text.Json;

namespace Application.Core.Report_core.Queries;

// Versioned fingerprint of the freshly authorized definition and exact saved
// layout. No runtime rows or credentials. Enqueue and capture must use the same
// contract. Current authorization and source revalidation remain mandatory.
public static class IndependentExportDefinitionStamp
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);

    public static string Compute(IndependentReportDesignDto report,IndependentSavedLayout? layout)
    {
        if(report==null||report.Guid==Guid.Empty||
            (layout!=null&&(layout.ReportGuid!=report.Guid||layout.RevisionGuid==Guid.Empty||layout.Document==null)))
            throw IndependentExportJobRequest.Denied();
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new{version=1,report,layout},Json);
        if(bytes.Length>4_000_000)throw IndependentExportJobRequest.Denied();
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
