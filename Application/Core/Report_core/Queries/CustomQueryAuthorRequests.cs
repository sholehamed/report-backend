using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record CustomQueryDraftItem(Guid QueryGuid,Guid RevisionGuid,int Version,string Title,DateTime Created);
public sealed record CustomQueryDraftPage(int Page,bool HasMore,IReadOnlyList<CustomQueryDraftItem> Items);
public sealed record CustomQueryAuthorAccess(bool CanAuthor,bool CanPreview=false,bool CanDesign=false,bool CanCompose=false,bool CanManageParameters=false,bool CanUseTableOptions=false,bool CanUseParameterCascades=false,bool CanUseQueryOptions=false,bool CanUseQueryInputBindings=false,bool CanUseViewOptions=false,bool CanUseFkSuggestions=false,bool CanUseIndependentReports=false,bool CanUseIndependentLookups=false,bool CanUseIndependentTableLayouts=false)
{
    public bool ExecutionAllowed=>false;
}
public sealed record CustomQueryAccessQuery():IRequest<CustomQueryAuthorAccess>,ISensitiveRequest;
public sealed record CustomQueryListQuery(Guid CatalogGuid,int Page):IRequest<CustomQueryDraftPage>,ISensitiveRequest;
public sealed record CustomQueryAnalyzeCommand(CustomQueryDraft Draft):IRequest<QueryDraftAnalysis>,ISensitiveRequest;
public sealed record CustomQueryCreateCommand(CustomQueryDraft Draft):IRequest<CustomQueryDraftSnapshot>,ISensitiveRequest;
public sealed record CustomQueryReadQuery(Guid QueryGuid,Guid? RevisionGuid):IRequest<CustomQueryDraftSnapshot>,ISensitiveRequest;
public sealed record CustomQuerySaveCommand(Guid QueryGuid,Guid ExpectedRevisionGuid,CustomQueryDraft Draft):IRequest<CustomQueryDraftSnapshot>,ISensitiveRequest;
public sealed record CustomQueryHistoryQuery(Guid QueryGuid,int Page):IRequest<CustomQueryDraftPage>,ISensitiveRequest;

public sealed class CustomQueryAuthorHandler(CustomQueryDraftStore store,IConfiguration configuration):
    IRequestHandler<CustomQueryAccessQuery,CustomQueryAuthorAccess>,
    IRequestHandler<CustomQueryListQuery,CustomQueryDraftPage>,
    IRequestHandler<CustomQueryAnalyzeCommand,QueryDraftAnalysis>,
    IRequestHandler<CustomQueryCreateCommand,CustomQueryDraftSnapshot>,
    IRequestHandler<CustomQueryReadQuery,CustomQueryDraftSnapshot>,
    IRequestHandler<CustomQuerySaveCommand,CustomQueryDraftSnapshot>,
    IRequestHandler<CustomQueryHistoryQuery,CustomQueryDraftPage>
{
    public async Task<CustomQueryAuthorAccess> Handle(CustomQueryAccessQuery request,CancellationToken ct)
    {
        var canAuthor=await store.CanAuthor();
        var canPreview=canAuthor&&configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")&&
            configuration.GetValue<bool>("Report:EnableCustomQueryPreview");
        var canDesign=canPreview&&configuration.GetValue<bool>("Report:EnableQueryReportDesigns");
        var canCompose=canAuthor&&ComposedReportDesignHandler.Enabled(configuration);
        // Discovery only: each independent endpoint still resolves scope and source permissions.
        var canUseIndependentReports=canPreview&&configuration.GetValue<bool>("Report:EnableIndependentDatasetDesigns")&&
            (canDesign||canCompose);
        var canUseIndependentLookups=canUseIndependentReports&&
            configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups")&&
            (ReportParameterProfileHandler.TableOptionsEnabled(configuration)||ReportParameterProfileHandler.QueryOptionsEnabled(configuration));
        return new(canAuthor,canPreview,canDesign,
            canCompose,
            canAuthor&&ReportParameterProfileHandler.Enabled(configuration),
            canAuthor&&ReportParameterProfileHandler.TableOptionsEnabled(configuration),
            canAuthor&&ReportParameterProfileHandler.CascadesEnabled(configuration),
            canAuthor&&ReportParameterProfileHandler.QueryOptionsEnabled(configuration),
            canAuthor&&ReportParameterProfileHandler.QueryInputBindingsEnabled(configuration),
            canAuthor&&ReportParameterProfileHandler.ViewOptionsEnabled(configuration),
            canAuthor&&ReportParameterProfileHandler.FkSuggestionsEnabled(configuration),
            canUseIndependentReports,canUseIndependentLookups,
            canUseIndependentReports&&configuration.GetValue<bool>("Report:EnableIndependentTableLayouts"));
    }
    public Task<CustomQueryDraftPage> Handle(CustomQueryListQuery request,CancellationToken ct)
        =>store.List(request.CatalogGuid,request.Page,ct);
    public Task<QueryDraftAnalysis> Handle(CustomQueryAnalyzeCommand request,CancellationToken ct)
        =>store.Analyze(request.Draft,ct);
    public Task<CustomQueryDraftSnapshot> Handle(CustomQueryCreateCommand request,CancellationToken ct)
        =>store.Create(request.Draft,ct);
    public Task<CustomQueryDraftSnapshot> Handle(CustomQueryReadQuery request,CancellationToken ct)
        =>store.Read(request.QueryGuid,request.RevisionGuid,ct);
    public Task<CustomQueryDraftSnapshot> Handle(CustomQuerySaveCommand request,CancellationToken ct)
        =>store.Save(request.QueryGuid,request.ExpectedRevisionGuid,request.Draft,ct);
    public Task<CustomQueryDraftPage> Handle(CustomQueryHistoryQuery request,CancellationToken ct)
        =>store.History(request.QueryGuid,request.Page,ct);
}

public sealed record CustomQueryPreviewCommand(Guid QueryGuid,Guid RevisionGuid,
    IReadOnlyDictionary<string,string?> Values):IRequest<CustomQueryPreviewResult>,ISensitiveRequest;
public sealed class CustomQueryPreviewHandler(CustomQueryMetadataService service):IRequestHandler<CustomQueryPreviewCommand,CustomQueryPreviewResult>
{
    public Task<CustomQueryPreviewResult> Handle(CustomQueryPreviewCommand request,CancellationToken ct)
        =>service.Preview(request.QueryGuid,request.RevisionGuid,request.Values,ct);
}
