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

public sealed record ReportParameterFkSuggestionResult(string DesignKind,Guid DesignGuid,ReportParameterBinding Binding,IReadOnlyList<ReportParameterLookupSuggestion> Suggestions)
{
    public bool ExecutionAllowed=>false;
}
public sealed record ParameterProfileFkSuggestionsQuery(string DesignKind,Guid DesignGuid,ReportParameterBinding Binding):IRequest<ReportParameterFkSuggestionResult>,ISensitiveRequest;

public sealed record ParameterProfileOptionsQuery(string DesignKind,Guid DesignGuid,ReportParameterTableSource Source,int Page=1,string? Search=null):IRequest<ReportParameterLookupPage>,ISensitiveRequest;
public sealed record ParameterProfileSavedOptionsQuery(Guid ProfileGuid,Guid ParameterId,int Page=1,string? Search=null,IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<ReportParameterLookupPage>,ISensitiveRequest;

public sealed record ParameterProfileDependentOptionsQuery(string DesignKind,Guid DesignGuid,ReportParameterDocument Document,Guid ParameterId,
    IReadOnlyList<ReportParameterInput>? Inputs,int Page=1,string? Search=null):IRequest<ReportParameterLookupPage>,ISensitiveRequest;

public sealed record ParameterProfileQueryOptionsQuery(string DesignKind,Guid DesignGuid,ReportParameterQuerySource Source,int Page=1,string? Search=null):IRequest<ReportParameterLookupPage>,ISensitiveRequest;
public sealed record ParameterProfileQuerySourceColumnsQuery(string DesignKind,Guid DesignGuid,Guid QueryGuid,Guid RevisionGuid):IRequest<CustomQueryVerifiedMetadata>,ISensitiveRequest;

public sealed record ParameterProfileQuerySourceInputsQuery(string DesignKind,Guid DesignGuid,Guid QueryGuid,Guid RevisionGuid):IRequest<QueryLookupInputCatalog>,ISensitiveRequest;
public sealed record ParameterProfileBoundQuerySourceColumnsQuery(string DesignKind,Guid DesignGuid,Guid QueryGuid,Guid RevisionGuid,
    IReadOnlyList<QueryLookupInput> SampleInputs):IRequest<CustomQueryVerifiedMetadata>,ISensitiveRequest;

public sealed class ReportParameterProfileHandler(ReportParameterProfileService profiles,IConfiguration configuration):
    IRequestHandler<ParameterProfileTargetsQuery,ReportParameterTargetCatalog>,
    IRequestHandler<ParameterProfileValidateCommand,ReportParameterProfileValidation>,
    IRequestHandler<ParameterProfileCreateCommand,ReportParameterProfileDto>,
    IRequestHandler<ParameterProfileListQuery,ReportParameterProfilePage>,
    IRequestHandler<ParameterProfileOpenQuery,ReportParameterProfileDto>,
    IRequestHandler<ParameterProfilePreviewQuery,ReportParameterProfilePreview>,
    IRequestHandler<ParameterProfileOptionsQuery,ReportParameterLookupPage>,
    IRequestHandler<ParameterProfileFkSuggestionsQuery,ReportParameterFkSuggestionResult>,
    IRequestHandler<ParameterProfileSavedOptionsQuery,ReportParameterLookupPage>,
    IRequestHandler<ParameterProfileDependentOptionsQuery,ReportParameterLookupPage>,
    IRequestHandler<ParameterProfileQueryOptionsQuery,ReportParameterLookupPage>,
    IRequestHandler<ParameterProfileQuerySourceColumnsQuery,CustomQueryVerifiedMetadata>,
    IRequestHandler<ParameterProfileQuerySourceInputsQuery,QueryLookupInputCatalog>,
    IRequestHandler<ParameterProfileBoundQuerySourceColumnsQuery,CustomQueryVerifiedMetadata>
{
    public static bool Enabled(IConfiguration configuration)
        =>configuration.GetValue<bool>("Report:EnableReportParameterProfiles")&&
            configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")&&
            configuration.GetValue<bool>("Report:EnableCustomQueryPreview")&&
            (configuration.GetValue<bool>("Report:EnableQueryReportDesigns")||ComposedReportDesignHandler.Enabled(configuration));

    public static bool TableOptionsEnabled(IConfiguration configuration)
        =>Enabled(configuration)&&configuration.GetValue<bool>("Report:EnableParameterTableLookups");

    public static bool FkSuggestionsEnabled(IConfiguration configuration)
        =>TableOptionsEnabled(configuration)&&configuration.GetValue<bool>("Report:EnableParameterFkSuggestions");

    public static bool ViewOptionsEnabled(IConfiguration configuration)
        =>TableOptionsEnabled(configuration)&&configuration.GetValue<bool>("Report:EnableParameterViewLookups");

    public static bool CascadesEnabled(IConfiguration configuration)
        =>TableOptionsEnabled(configuration)&&configuration.GetValue<bool>("Report:EnableParameterCascades");

    public static bool QueryOptionsEnabled(IConfiguration configuration)
        =>Enabled(configuration)&&ReportParameterQueryLookupShape.Enabled(configuration);

    public static bool QueryInputBindingsEnabled(IConfiguration configuration)
        =>Enabled(configuration)&&ReportParameterQueryInputBinding.Enabled(configuration);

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
    public Task<ReportParameterFkSuggestionResult> Handle(ParameterProfileFkSuggestionsQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.ForeignKeySuggestions(request.DesignKind,request.DesignGuid,request.Binding,ct);
    }
    public Task<ReportParameterLookupPage> Handle(ParameterProfileOptionsQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.Options(request.DesignKind,request.DesignGuid,request.Source,request.Page,ct,request.Search);
    }
    public Task<ReportParameterLookupPage> Handle(ParameterProfileSavedOptionsQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.SavedOptions(request.ProfileGuid,request.ParameterId,request.Page,ct,request.Search,request.Inputs);
    }
    public Task<ReportParameterLookupPage> Handle(ParameterProfileDependentOptionsQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.DependentOptions(request.DesignKind,request.DesignGuid,request.Document,request.ParameterId,request.Inputs,request.Page,ct,request.Search);
    }
    public Task<ReportParameterLookupPage> Handle(ParameterProfileQueryOptionsQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.QueryOptions(request.DesignKind,request.DesignGuid,request.Source,request.Page,ct,request.Search);
    }
    public Task<CustomQueryVerifiedMetadata> Handle(ParameterProfileQuerySourceColumnsQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.QuerySourceColumns(request.DesignKind,request.DesignGuid,request.QueryGuid,request.RevisionGuid,ct);
    }
    public Task<QueryLookupInputCatalog> Handle(ParameterProfileQuerySourceInputsQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.QuerySourceInputs(request.DesignKind,request.DesignGuid,request.QueryGuid,request.RevisionGuid,ct);
    }
    public Task<CustomQueryVerifiedMetadata> Handle(ParameterProfileBoundQuerySourceColumnsQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.BoundQuerySourceColumns(request.DesignKind,request.DesignGuid,request.QueryGuid,request.RevisionGuid,request.SampleInputs,ct);
    }
    public Task<ReportParameterProfilePreview> Handle(ParameterProfilePreviewQuery request,CancellationToken ct)
    {
        RequireEnabled();return profiles.Preview(request.ProfileGuid,request.Inputs,ct);
    }
}
