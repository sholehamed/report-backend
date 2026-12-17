using System.Text.Json.Serialization;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentLayoutOpenQuery(Guid ReportGuid,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentLayoutState>,ISensitiveRequest;
public sealed record IndependentLayoutSaveCommand(Guid ReportGuid,
    [property:JsonRequired] Guid? ExpectedRevisionGuid,
    IndependentLayoutDocument Document,IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentLayoutState>,ISensitiveRequest;
public sealed record IndependentVisualLayoutSaveCommand(Guid ReportGuid,
    [property:JsonRequired] Guid? ExpectedRevisionGuid,
    [property:JsonRequired] IndependentVisualLayout? VisualLayout,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentLayoutState>,ISensitiveRequest;
public sealed record IndependentPivotSaveCommand(Guid ReportGuid,
    [property:JsonRequired] Guid? ExpectedRevisionGuid,
    [property:JsonRequired] IReadOnlyList<ReportAdvancedPivotDefinition> Pivots,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentLayoutState>,ISensitiveRequest;
public sealed record IndependentSavedPivotPreviewQuery(Guid ReportGuid,
    [property:JsonRequired] Guid ExpectedRevisionGuid,Guid DatasetGuid,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentSavedPivotPreview>,ISensitiveRequest;
public sealed record IndependentSavedPivotPreview(Guid ReportGuid,Guid RevisionGuid,ReportAdvancedPivotResult Result);
public sealed record IndependentLayoutPreviewQuery(Guid ReportGuid,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentLayoutPreview>,ISensitiveRequest;
public sealed record IndependentLayoutState(Guid ReportGuid,Guid? RevisionGuid,IndependentLayoutDocument? Document);

public sealed class IndependentReportLayoutHandler(IndependentReportLayoutStore store,IndependentReportLayoutRuntime runtime):
    IRequestHandler<IndependentLayoutOpenQuery,IndependentLayoutState>,
    IRequestHandler<IndependentLayoutSaveCommand,IndependentLayoutState>,
    IRequestHandler<IndependentVisualLayoutSaveCommand,IndependentLayoutState>,
    IRequestHandler<IndependentLayoutPreviewQuery,IndependentLayoutPreview>,
    IRequestHandler<IndependentPivotSaveCommand,IndependentLayoutState>,
    IRequestHandler<IndependentSavedPivotPreviewQuery,IndependentSavedPivotPreview>
{
    public Task<IndependentLayoutPreview> Handle(IndependentLayoutPreviewQuery r,CancellationToken ct)
        =>runtime.Preview(r.ReportGuid,r.Inputs,ct);
    public Task<IndependentSavedPivotPreview> Handle(IndependentSavedPivotPreviewQuery r,CancellationToken ct)
        =>runtime.PreviewSavedPivot(r.ReportGuid,r.ExpectedRevisionGuid,r.DatasetGuid,r.Inputs,ct);
    public async Task<IndependentLayoutState> Handle(IndependentLayoutOpenQuery r,CancellationToken ct)
    {
        var saved=await store.Open(r.ReportGuid,r.Inputs,ct);
        return new(r.ReportGuid,saved?.RevisionGuid,saved?.Document);
    }
    public async Task<IndependentLayoutState> Handle(IndependentPivotSaveCommand r,CancellationToken ct)
    {
        var saved=await store.SavePivots(r.ReportGuid,r.ExpectedRevisionGuid,r.Pivots,r.Inputs,ct);
        return new(saved.ReportGuid,saved.RevisionGuid,saved.Document);
    }
    public async Task<IndependentLayoutState> Handle(IndependentVisualLayoutSaveCommand r,CancellationToken ct)
    {
        var saved=await store.SaveVisualLayout(r.ReportGuid,r.ExpectedRevisionGuid,r.VisualLayout,r.Inputs,ct);
        return new(saved.ReportGuid,saved.RevisionGuid,saved.Document);
    }
    public async Task<IndependentLayoutState> Handle(IndependentLayoutSaveCommand r,CancellationToken ct)
    {
        var saved=await store.Save(r.ReportGuid,r.ExpectedRevisionGuid,r.Document,r.Inputs,ct);
        return new(saved.ReportGuid,saved.RevisionGuid,saved.Document);
    }
}
