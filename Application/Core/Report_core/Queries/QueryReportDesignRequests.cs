using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record QueryReportDesignItem(Guid Guid,string Name);
public sealed record QueryReportDesignPage(int Page,bool HasMore,IReadOnlyList<QueryReportDesignItem> Items);
public sealed record QueryReportDesignListQuery(Guid QueryGuid,Guid RevisionGuid,int Page):IRequest<QueryReportDesignPage>,ISensitiveRequest;
public sealed record QueryReportTableSelection(Guid CatalogGuid,Guid TableGuid,IReadOnlyList<Guid> FieldGuids);
public sealed record QueryReportDesignCreateCommand(string Name,Guid QueryGuid,Guid RevisionGuid,IReadOnlyList<int> SelectedOrdinals,
    IReadOnlyDictionary<string,string?> Values,QueryReportTableSelection? TableSource=null):IRequest<QueryReportDesignDto>,ISensitiveRequest;
public sealed record QueryReportDesignReadQuery(Guid DesignGuid,IReadOnlyDictionary<string,string?> Values):IRequest<QueryReportDesignDto>,ISensitiveRequest;
public sealed record QueryReportDesignPreviewQuery(Guid DesignGuid,IReadOnlyDictionary<string,string?> Values):IRequest<QueryReportDesignPreview>,ISensitiveRequest;

public sealed class QueryReportDesignHandler(QueryReportDesignService service,CustomQueryDraftStore store,IConfiguration configuration,ICustomQueryMetadataVerifier verifier):
    IRequestHandler<QueryReportDesignListQuery,QueryReportDesignPage>,
    IRequestHandler<QueryReportDesignCreateCommand,QueryReportDesignDto>,
    IRequestHandler<QueryReportDesignReadQuery,QueryReportDesignDto>,
    IRequestHandler<QueryReportDesignPreviewQuery,QueryReportDesignPreview>
{
    private void RequireEnabled()
    {
        if(!configuration.GetValue<bool>("Report:EnableQueryReportDesigns")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview"))
            throw new ServiceExeption("طرح گزارش کوئری در دسترس نیست.");
    }
    public Task<QueryReportDesignPage> Handle(QueryReportDesignListQuery request,CancellationToken ct)
    {
        RequireEnabled();return service.List(request.QueryGuid,request.RevisionGuid,request.Page,store,ct);
    }
    public Task<QueryReportDesignDto> Handle(QueryReportDesignCreateCommand request,CancellationToken ct)
    {
        RequireEnabled();
        if(request.TableSource!=null)
        {
            if(request.QueryGuid!=Guid.Empty||request.RevisionGuid!=Guid.Empty||
                request.SelectedOrdinals==null||request.SelectedOrdinals.Count!=0||request.Values==null||request.Values.Count!=0||
                !configuration.GetValue<bool>("Report:EnableIndependentDatasetDesigns"))
                throw new ServiceExeption("انتخاب منبع گزارش معتبر نیست.");
            return store.CreateTableDesign(request.Name,request.TableSource,verifier,ct);
        }
        return service.Create(request.Name,request.QueryGuid,request.RevisionGuid,request.SelectedOrdinals,request.Values,ct);
    }
    public Task<QueryReportDesignDto> Handle(QueryReportDesignReadQuery request,CancellationToken ct)
    {
        RequireEnabled();return service.Read(request.DesignGuid,request.Values,ct);
    }
    public Task<QueryReportDesignPreview> Handle(QueryReportDesignPreviewQuery request,CancellationToken ct)
    {
        RequireEnabled();return service.Preview(request.DesignGuid,request.Values,ct);
    }
}
