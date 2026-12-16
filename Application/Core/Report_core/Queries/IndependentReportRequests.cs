namespace Application.Core.Report_core.Queries;

public sealed record IndependentDraftCaptureCommand(IndependentDatasetManifest Manifest):IRequest<IndependentReportDraftDto>,ISensitiveRequest;
public sealed record IndependentDraftReadQuery(Guid DraftGuid):IRequest<IndependentReportDraftDto>,ISensitiveRequest;
public sealed record IndependentDraftDiscardCommand(Guid DraftGuid):IRequest<bool>,ISensitiveRequest;
public sealed record IndependentDraftValidateCommand(Guid DraftGuid,ReportParameterDocument Document,
    IReadOnlyList<ReportParameterInput>? SampleInputs=null):IRequest<IndependentReportDraftValidation>,ISensitiveRequest;
public sealed record IndependentDraftOptionsQuery(Guid DraftGuid,ReportParameterDocument Document,Guid ParameterId,
    IReadOnlyList<ReportParameterInput>? Inputs=null,int Page=1,string? Search=null):IRequest<ReportParameterLookupPage>,ISensitiveRequest;
public sealed record IndependentDraftQuerySourceInputsQuery(Guid DraftGuid,Guid QueryGuid,Guid RevisionGuid):IRequest<QueryLookupInputCatalog>,ISensitiveRequest;
public sealed record IndependentDraftQuerySourceColumnsQuery(Guid DraftGuid,Guid QueryGuid,Guid RevisionGuid):IRequest<CustomQueryVerifiedMetadata>,ISensitiveRequest;
public sealed record IndependentDraftBoundQuerySourceColumnsQuery(Guid DraftGuid,Guid QueryGuid,Guid RevisionGuid,
    IReadOnlyList<QueryLookupInput> SampleInputs):IRequest<CustomQueryVerifiedMetadata>,ISensitiveRequest;
public sealed record IndependentReportCreateCommand(Guid DraftGuid,string Name,ReportParameterDocument Document,
    IReadOnlyList<ReportParameterInput>? SampleInputs=null):IRequest<IndependentReportDraftSaved>,ISensitiveRequest;
public sealed record IndependentReportListQuery(int Page=1):IRequest<IndependentReportDesignPage>,ISensitiveRequest;
public sealed record IndependentReportDefinitionQuery(Guid ReportGuid):IRequest<IndependentReportSavedDefinition>,ISensitiveRequest;
public sealed record IndependentReportOptionsQuery(Guid ReportGuid,Guid ParameterId,
    IReadOnlyList<ReportParameterInput>? Inputs=null,int Page=1,string? Search=null):IRequest<ReportParameterLookupPage>,ISensitiveRequest;
public sealed record IndependentReportPreviewQuery(Guid ReportGuid,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentReportPreview>,ISensitiveRequest;

public sealed record IndependentPivotPreviewQuery(Guid ReportGuid,ReportPivotDefinition Definition,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<ReportPivotResult>,ISensitiveRequest;

public sealed record IndependentAdvancedPivotPreviewQuery(Guid ReportGuid,ReportAdvancedPivotDefinition Definition,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<ReportAdvancedPivotResult>,ISensitiveRequest;

public sealed class IndependentReportHandler(IndependentReportDraftService drafts,IndependentReportDesignStore store,
    IndependentReportOptionsService options,IndependentReportPreviewService preview):
    IRequestHandler<IndependentDraftCaptureCommand,IndependentReportDraftDto>,
    IRequestHandler<IndependentDraftReadQuery,IndependentReportDraftDto>,
    IRequestHandler<IndependentDraftDiscardCommand,bool>,
    IRequestHandler<IndependentDraftValidateCommand,IndependentReportDraftValidation>,
    IRequestHandler<IndependentDraftOptionsQuery,ReportParameterLookupPage>,
    IRequestHandler<IndependentDraftQuerySourceInputsQuery,QueryLookupInputCatalog>,
    IRequestHandler<IndependentDraftQuerySourceColumnsQuery,CustomQueryVerifiedMetadata>,
    IRequestHandler<IndependentDraftBoundQuerySourceColumnsQuery,CustomQueryVerifiedMetadata>,
    IRequestHandler<IndependentReportCreateCommand,IndependentReportDraftSaved>,
    IRequestHandler<IndependentReportListQuery,IndependentReportDesignPage>,
    IRequestHandler<IndependentReportDefinitionQuery,IndependentReportSavedDefinition>,
    IRequestHandler<IndependentReportOptionsQuery,ReportParameterLookupPage>,
    IRequestHandler<IndependentReportPreviewQuery,IndependentReportPreview>,
    IRequestHandler<IndependentPivotPreviewQuery,ReportPivotResult>,
    IRequestHandler<IndependentAdvancedPivotPreviewQuery,ReportAdvancedPivotResult>
{
    public Task<IndependentReportDraftDto> Handle(IndependentDraftCaptureCommand r,CancellationToken ct)
        =>drafts.Capture(r.Manifest,ct);
    public Task<IndependentReportDraftDto> Handle(IndependentDraftReadQuery r,CancellationToken ct)
        =>drafts.Read(r.DraftGuid,ct);
    public Task<bool> Handle(IndependentDraftDiscardCommand r,CancellationToken ct)
        =>drafts.Discard(r.DraftGuid,ct);
    public Task<IndependentReportDraftValidation> Handle(IndependentDraftValidateCommand r,CancellationToken ct)
        =>drafts.Validate(r.DraftGuid,r.Document,r.SampleInputs,ct);
    public Task<ReportParameterLookupPage> Handle(IndependentDraftOptionsQuery r,CancellationToken ct)
        =>drafts.Options(r.DraftGuid,r.Document,r.ParameterId,r.Page,r.Inputs,r.Search,ct);
    public Task<QueryLookupInputCatalog> Handle(IndependentDraftQuerySourceInputsQuery r,CancellationToken ct)
        =>drafts.QuerySourceInputs(r.DraftGuid,r.QueryGuid,r.RevisionGuid,ct);
    public Task<CustomQueryVerifiedMetadata> Handle(IndependentDraftQuerySourceColumnsQuery r,CancellationToken ct)
        =>drafts.QuerySourceColumns(r.DraftGuid,r.QueryGuid,r.RevisionGuid,ct);
    public Task<CustomQueryVerifiedMetadata> Handle(IndependentDraftBoundQuerySourceColumnsQuery r,CancellationToken ct)
        =>drafts.BoundQuerySourceColumns(r.DraftGuid,r.QueryGuid,r.RevisionGuid,r.SampleInputs,ct);
    public Task<IndependentReportDraftSaved> Handle(IndependentReportCreateCommand r,CancellationToken ct)
        =>drafts.Create(r.DraftGuid,r.Name,r.Document,r.SampleInputs,ct);
    public Task<IndependentReportDesignPage> Handle(IndependentReportListQuery r,CancellationToken ct)
        =>store.List(r.Page,ct);
    public Task<IndependentReportSavedDefinition> Handle(IndependentReportDefinitionQuery r,CancellationToken ct)
        =>drafts.SavedDefinition(r.ReportGuid,ct);
    public Task<ReportParameterLookupPage> Handle(IndependentReportOptionsQuery r,CancellationToken ct)
        =>options.SavedOptions(r.ReportGuid,r.ParameterId,r.Page,r.Inputs,r.Search,ct);
    public Task<IndependentReportPreview> Handle(IndependentReportPreviewQuery r,CancellationToken ct)
        =>preview.Preview(r.ReportGuid,r.Inputs,ct);
    public Task<ReportPivotResult> Handle(IndependentPivotPreviewQuery r,CancellationToken ct)
        =>preview.PreviewPivot(r.ReportGuid,r.Definition,r.Inputs,ct);
    public Task<ReportAdvancedPivotResult> Handle(IndependentAdvancedPivotPreviewQuery r,CancellationToken ct)
        =>preview.PreviewAdvancedPivot(r.ReportGuid,r.Definition,r.Inputs,ct);
}
