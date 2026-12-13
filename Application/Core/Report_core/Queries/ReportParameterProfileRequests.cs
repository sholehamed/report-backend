using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record ParameterProfileTargetsQuery(string DesignKind,Guid DesignGuid):IRequest<ReportParameterTargetCatalog>,ISensitiveRequest;
public sealed record ParameterProfileValidateCommand(string DesignKind,Guid DesignGuid,ReportParameterDocument Document,
    IReadOnlyList<ReportParameterInput>? SampleInputs):IRequest<ReportParameterProfileValidation>,ISensitiveRequest;
public sealed record ParameterProfileCreateCommand(string Name,string DesignKind,Guid DesignGuid,ReportParameterDocument Document,
    IReadOnlyList<ReportParameterInput>? SampleInputs):IRequest<ReportParameterProfileDto>,ISensitiveRequest;
public sealed record ParameterProfileListQuery(string DesignKind,Guid DesignGuid,int Page):IRequest<ReportParameterProfilePage>,ISensitiveRequest;
public sealed record ParameterProfileOpenQuery(Guid ProfileGuid):IRequest<ReportParameterProfileDto>,ISensitiveRequest;
public sealed record ParameterProfilePreviewQuery(Guid ProfileGuid,IReadOnlyList<ReportParameterInput>? Inputs):IRequest<ReportParameterProfilePreview>,ISensitiveRequest;

public sealed class ReportParameterProfileHandler(ReportParameterProfileService profiles,IConfiguration configuration):
    IRequestHandler<ParameterProfileTargetsQuery,ReportParameterTargetCatalog>,
    IRequestHandler<ParameterProfileValidateCommand,ReportParameterProfileValidation>,
    IRequestHandler<ParameterProfileCreateCommand,ReportParameterProfileDto>,
    IRequestHandler<ParameterProfileListQuery,ReportParameterProfilePage>,
    IRequestHandler<ParameterProfileOpenQuery,ReportParameterProfileDto>,
    IRequestHandler<ParameterProfilePreviewQuery,ReportParameterProfilePreview>
{
    public static bool Enabled(IConfiguration configuration)
        =>configuration.GetValue<bool>("Report:EnableReportParameterProfiles")&&
            configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")&&
            configuration.GetValue<bool>("Report:EnableCustomQueryPreview")&&
            (configuration.GetValue<bool>("Report:EnableQueryReportDesigns")||ComposedReportDesignHandler.Enabled(configuration));

    private void RequireEnabled()
    {
        if(!Enabled(configuration))throw new ServiceExeption("مدیریت پارامترهای گزارش در دسترس نیست.");
    }

    public Task<ReportParameterTargetCatalog> Handle(ParameterProfileTargetsQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.DescribeTargets(request.DesignKind,request.DesignGuid,ct);
    }
    public Task<ReportParameterProfileValidation> Handle(ParameterProfileValidateCommand request,CancellationToken ct)
    {
        RequireEnabled();return profiles.Validate(request.DesignKind,request.DesignGuid,request.Document,request.SampleInputs,ct);
    }
    public Task<ReportParameterProfileDto> Handle(ParameterProfileCreateCommand request,CancellationToken ct)
    {
        RequireEnabled();return profiles.Create(request.Name,request.DesignKind,request.DesignGuid,request.Document,request.SampleInputs,ct);
    }
    public Task<ReportParameterProfilePage> Handle(ParameterProfileListQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.List(request.DesignKind,request.DesignGuid,request.Page,ct);
    }
    public Task<ReportParameterProfileDto> Handle(ParameterProfileOpenQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.Open(request.ProfileGuid,ct);
    }
    public Task<ReportParameterProfilePreview> Handle(ParameterProfilePreviewQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.Preview(request.ProfileGuid,request.Inputs,ct);
    }
}
