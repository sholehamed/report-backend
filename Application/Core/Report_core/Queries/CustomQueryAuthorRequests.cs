namespace Application.Core.Report_core.Queries;

public sealed record CustomQueryDraftItem(Guid QueryGuid,Guid RevisionGuid,int Version,string Title,DateTime Created);
public sealed record CustomQueryDraftPage(int Page,bool HasMore,IReadOnlyList<CustomQueryDraftItem> Items);
public sealed record CustomQueryAuthorAccess(bool CanAuthor)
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

public sealed class CustomQueryAuthorHandler(CustomQueryDraftStore store):
    IRequestHandler<CustomQueryAccessQuery,CustomQueryAuthorAccess>,
    IRequestHandler<CustomQueryListQuery,CustomQueryDraftPage>,
    IRequestHandler<CustomQueryAnalyzeCommand,QueryDraftAnalysis>,
    IRequestHandler<CustomQueryCreateCommand,CustomQueryDraftSnapshot>,
    IRequestHandler<CustomQueryReadQuery,CustomQueryDraftSnapshot>,
    IRequestHandler<CustomQuerySaveCommand,CustomQueryDraftSnapshot>,
    IRequestHandler<CustomQueryHistoryQuery,CustomQueryDraftPage>
{
    public async Task<CustomQueryAuthorAccess> Handle(CustomQueryAccessQuery request,CancellationToken ct)
        =>new(await store.CanAuthor());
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
