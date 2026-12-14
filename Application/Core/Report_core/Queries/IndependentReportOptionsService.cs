using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Internal saved-authoring option discovery. No caller-supplied catalog, routes or lookup descriptors.
public sealed class IndependentReportOptionsService(IndependentReportDesignStore store,
    IndependentDatasetSourceResolver resolver,ReportFieldPolicy policy,ExternalService external,
    IConfiguration configuration,ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("گزینه‌های پارامتر گزارش در دسترس نیستند.");

    private void RequireEnabled()
    {
        if(!configuration.GetValue<bool>("Report:EnableIndependentDatasetDesigns")||
            !configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups")||
            !configuration.GetValue<bool>("Report:EnableReportParameterProfiles"))throw Denied();
    }

    public async Task<ReportParameterLookupPage> SavedOptions(Guid reportGuid,Guid parameterId,int page,
        IReadOnlyList<ReportParameterInput>? supplied=null,string? search=null,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            RequireEnabled();
            if(reportGuid==Guid.Empty||parameterId==Guid.Empty||page<1||page>ReportParameterLookupTypes.MaxPage||
                supplied?.Count>100)throw Denied();
            search=ReportParameterLookupTypes.NormalizeSearch(search);
            IReadOnlyList<ReportParameterInput>? inputs=null;
            if(supplied!=null)
            {
                var json=JsonSerializer.Serialize(supplied,Json);
                if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
                inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(json,Json)??throw Denied();
            }
            var saved=await store.ReadDefinition(reportGuid,token);
            var role=saved.Row.OwnerRoleGuid;
            var org=saved.Row.OrganizationGuid;
            var source=await resolver.Reopen(saved.Identity,token);
            if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            var result=await ReportParameterLookupBinding.Options(source.Identity.CatalogGuid,source.TargetCatalog.Targets,
                saved.Parameters,parameterId,inputs,page,search,org,configuration,lookup,queryLookup,token,allowRoot:true);
            RequireEnabled();
            var refreshed=await resolver.Reopen(saved.Identity,token);
            if(!refreshed.TargetCatalog.Targets.SequenceEqual(source.TargetCatalog.Targets)||
                policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
}
