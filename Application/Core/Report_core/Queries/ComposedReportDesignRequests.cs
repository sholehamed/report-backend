using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record ComposedDesignItem(Guid Guid,string Name);
public sealed record ComposedDesignPage(int Page,bool HasMore,IReadOnlyList<ComposedDesignItem> Items);
public sealed record ComposedDesignOpen(Guid Guid,string Name,CompositionDefinition Definition)
{
    public bool MetadataVerified=>false;
}
public sealed record CompositionInspectQuery(CompositionSourceRef Source):IRequest<CompositionSourceDescription>,ISensitiveRequest;
public sealed record CompositionVerifyQuery(CompositionPreviewRequest Request):IRequest<IReadOnlyList<CustomQueryVerifiedColumn>>,ISensitiveRequest;
public sealed record CompositionSampleQuery(CompositionPreviewRequest Request):IRequest<CompositionPreviewResult>,ISensitiveRequest;
public sealed record ComposedCreateCommand(string Name,CompositionDefinition Definition,CompositionRuntimeValues Values):IRequest<ComposedReportDesignDto>,ISensitiveRequest;
public sealed record ComposedListQuery(int Page):IRequest<ComposedDesignPage>,ISensitiveRequest;
public sealed record ComposedOpenQuery(Guid DesignGuid):IRequest<ComposedDesignOpen>,ISensitiveRequest;
public sealed record ComposedReadQuery(Guid DesignGuid,CompositionRuntimeValues Values):IRequest<ComposedReportDesignDto>,ISensitiveRequest;
public sealed record ComposedPreviewQuery(Guid DesignGuid,CompositionRuntimeValues Values):IRequest<ComposedReportDesignPreview>,ISensitiveRequest;

public sealed class ComposedReportDesignHandler(CustomQueryCompositionService composition,ComposedReportDesignService designs,IConfiguration configuration):
    IRequestHandler<CompositionInspectQuery,CompositionSourceDescription>,
    IRequestHandler<CompositionVerifyQuery,IReadOnlyList<CustomQueryVerifiedColumn>>,
    IRequestHandler<CompositionSampleQuery,CompositionPreviewResult>,
    IRequestHandler<ComposedCreateCommand,ComposedReportDesignDto>,
    IRequestHandler<ComposedListQuery,ComposedDesignPage>,
    IRequestHandler<ComposedOpenQuery,ComposedDesignOpen>,
    IRequestHandler<ComposedReadQuery,ComposedReportDesignDto>,
    IRequestHandler<ComposedPreviewQuery,ComposedReportDesignPreview>
{
    public static bool Enabled(IConfiguration configuration)
        =>configuration.GetValue<bool>("Report:EnableComposedReportDesigns")&&
            configuration.GetValue<bool>("Report:EnableComposedQueryPreview")&&
            configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")&&
            configuration.GetValue<bool>("Report:EnableCustomQueryPreview");
    private void RequireEnabled()
    {
        if(!Enabled(configuration))throw new ServiceExeption("طراحی گزارش ترکیبی در دسترس نیست.");
    }

    public Task<CompositionSourceDescription> Handle(CompositionInspectQuery request,CancellationToken ct)
    {
        RequireEnabled();return composition.Inspect(request.Source,ct);
    }
    public Task<IReadOnlyList<CustomQueryVerifiedColumn>> Handle(CompositionVerifyQuery request,CancellationToken ct)
    {
        RequireEnabled();return composition.Verify(request.Request,ct);
    }
    public Task<CompositionPreviewResult> Handle(CompositionSampleQuery request,CancellationToken ct)
    {
        RequireEnabled();return composition.Preview(request.Request,ct);
    }
    public Task<ComposedReportDesignDto> Handle(ComposedCreateCommand request,CancellationToken ct)
    {
        RequireEnabled();return designs.Create(request.Name,request.Definition,request.Values,ct);
    }
    public Task<ComposedDesignPage> Handle(ComposedListQuery request,CancellationToken ct)
    {
        RequireEnabled();return designs.List(request.Page,ct);
    }
    public Task<ComposedDesignOpen> Handle(ComposedOpenQuery request,CancellationToken ct)
    {
        RequireEnabled();return designs.Open(request.DesignGuid,ct);
    }
    public Task<ComposedReportDesignDto> Handle(ComposedReadQuery request,CancellationToken ct)
    {
        RequireEnabled();return designs.Read(request.DesignGuid,request.Values,ct);
    }
    public Task<ComposedReportDesignPreview> Handle(ComposedPreviewQuery request,CancellationToken ct)
    {
        RequireEnabled();return designs.Preview(request.DesignGuid,request.Values,ct);
    }
}
