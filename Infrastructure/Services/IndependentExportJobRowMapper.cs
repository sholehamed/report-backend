using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Domain.Entities;

namespace Infrastructure.Services;

public static class IndependentExportJobRowMapper
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("اطلاعات درخواست خروجی گزارش معتبر نیست.");

    public static IndependentExportJobRow ToRow(IndependentExportJob job)
    {
        var request=job.Request;
        return new(){
            GUID=job.Id,UserGuid=request.Owner.User,RoleGuid=request.Owner.Role,OrganizationGuid=request.Owner.Organization,
            ReportGuid=request.ReportGuid,RevisionGuid=request.RevisionGuid,DefinitionStamp=request.DefinitionStamp,
            Format=request.Format,IdempotencyKey=request.IdempotencyKey,InputsJson=request.InputsJson,Fingerprint=request.Fingerprint,
            Status=job.Status.ToString(),Revision=job.Revision,Attempts=job.Attempts,Lease=job.Lease,
            LeaseUntilUtcTicks=job.LeaseUntil?.UtcTicks,CreatedUtcTicks=job.Created.UtcTicks,UpdatedUtcTicks=job.Updated.UtcTicks,
            ArtifactLength=job.Artifact?.Length,ArtifactSha256=job.Artifact?.Sha256
        };
    }

    public static IndependentExportJob FromRow(IndependentExportJobRow row)
    {
        if(row==null||row.InputsJson==null||Encoding.UTF8.GetByteCount(row.InputsJson)>1_000_000||
            !Enum.TryParse<IndependentExportJobStatus>(row.Status,out var status)||status.ToString()!=row.Status||
            row.ArtifactLength.HasValue!=(row.ArtifactSha256!=null))throw Denied();
        try
        {
            var inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(row.InputsJson,Json)??throw Denied();
            var request=IndependentExportJobRequest.Freeze(new(row.UserGuid,row.RoleGuid,row.OrganizationGuid),
                row.ReportGuid,row.RevisionGuid,row.DefinitionStamp,row.Format,row.IdempotencyKey,inputs);
            if(request.InputsJson!=row.InputsJson||request.Fingerprint!=row.Fingerprint)throw Denied();
            return IndependentExportJob.Restore(row.GUID,request,status,row.Revision,row.Attempts,row.Lease,
                row.LeaseUntilUtcTicks is long until?new DateTimeOffset(until,TimeSpan.Zero):null,
                new DateTimeOffset(row.CreatedUtcTicks,TimeSpan.Zero),new DateTimeOffset(row.UpdatedUtcTicks,TimeSpan.Zero),
                row.ArtifactLength is long length?new IndependentExportArtifact(length,row.ArtifactSha256!):null);
        }
        catch(JsonException){throw Denied();}
        catch(ArgumentOutOfRangeException){throw Denied();}
    }
}
