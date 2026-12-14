using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Web.Endpoints;

// Deliberately not IAcceptsMetadata: the manual HTTP boundary must own content-type errors.
public sealed record IndependentReportRequestMetadata(Type RequestType);

public sealed class IndependentReportApiDescription(IModelMetadataProvider modelMetadata):IApiDescriptionProvider
{
    public int Order=>0;
    public void OnProvidersExecuting(ApiDescriptionProviderContext context){}

    public void OnProvidersExecuted(ApiDescriptionProviderContext context)
    {
        foreach(var description in context.Results)
        {
            var metadata=description.ActionDescriptor.EndpointMetadata
                .OfType<IndependentReportRequestMetadata>().SingleOrDefault();
            if(metadata==null)continue;
            if(description.ParameterDescriptions.Any(p=>p.Source==BindingSource.Body))continue;
            description.ParameterDescriptions.Add(new ApiParameterDescription
            {
                Name="request",Type=metadata.RequestType,Source=BindingSource.Body,
                ModelMetadata=modelMetadata.GetMetadataForType(metadata.RequestType),IsRequired=true
            });
            description.SupportedRequestFormats.Add(new ApiRequestFormat{MediaType="application/json"});
        }
    }
}
