using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Internal shared membership gate; the owning catalog and targets must already be server-resolved.
internal static class ReportParameterLookupBinding
{
    private static ServiceExeption Denied()=>new("تعریف پارامترهای گزارش در دسترس نیست یا با منابع طرح سازگار نیست.");

    internal static async Task<ReportParameterBindings> Bind(Guid catalogGuid,IReadOnlyList<ReportParameterTarget> targets,
        ReportParameterDocument document,IReadOnlyList<ReportParameterInput>? inputs,Guid org,
        IConfiguration configuration,ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup,
        CancellationToken ct,bool allowDynamic=true)
    {
        ct.ThrowIfCancellationRequested();
        if(!allowDynamic)
        {
            var scalar=ReportParameterContract.Bind(document,targets,inputs,org);
            if(scalar.FilterValues.Count!=0)throw Denied();
            return scalar;
        }
        var (bound,requirements)=ReportParameterContract.BindForProfile(document,targets,inputs,org);
        if(bound.FilterValues.Count!=0)throw Denied();
        if(requirements.Count==0)return bound;
        if(catalogGuid==Guid.Empty||
            requirements.Any(r=>r.Conditions.Count>0)&&!configuration.GetValue<bool>("Report:EnableParameterCascades"))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            foreach(var requirement in requirements)
            {
                budget.Token.ThrowIfCancellationRequested();
                await VerifyLookup(catalogGuid,requirement,lookup,queryLookup,budget.Token);
            }
            budget.Token.ThrowIfCancellationRequested();
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
        return bound;
    }

    internal static Task VerifyLookup(Guid catalogGuid,ParameterLookupRequirement requirement,
        ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup,CancellationToken ct)
    {
        if(requirement.QuerySource!=null)
        {
            if(requirement.Source!=null||requirement.Conditions.Count!=0)throw Denied();
            return requirement.QueryInputs!=null
                ?queryLookup.VerifyBoundValues(catalogGuid,requirement.QuerySource,requirement.QueryInputs,requirement.Values,ct)
                :queryLookup.VerifyValues(catalogGuid,requirement.QuerySource,requirement.Values,ct);
        }
        if(requirement.QueryInputs!=null)throw Denied();
        return lookup.VerifyValues(catalogGuid,requirement.Source??throw Denied(),requirement.Values,ct,requirement.Conditions);
    }

    internal static async Task<ReportParameterLookupPage> Options(Guid catalogGuid,IReadOnlyList<ReportParameterTarget> targets,
        ReportParameterDocument document,Guid parameterId,IReadOnlyList<ReportParameterInput>? inputs,int page,string? search,Guid org,
        IConfiguration configuration,ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup,CancellationToken ct,bool allowRoot=false)
    {
        if(page<1||page>ReportParameterLookupTypes.MaxPage)throw Denied();
        search=ReportParameterLookupTypes.NormalizeSearch(search);
        var requirements=ReportParameterContract.BindOptionContext(document,targets,parameterId,inputs,org,allowRoot);
        if(requirements.Any(r=>r.Conditions.Count>0)&&!configuration.GetValue<bool>("Report:EnableParameterCascades")||
            requirements.Any(r=>r.QueryInputs!=null)&&!ReportParameterQueryInputBinding.Enabled(configuration))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            foreach(var requirement in requirements.Take(requirements.Count-1))
                await VerifyLookup(catalogGuid,requirement,lookup,queryLookup,budget.Token);
            var child=requirements[^1];
            if(child.QuerySource!=null)
            {
                if(child.Source!=null||child.Conditions.Count!=0)throw Denied();
                if(child.QueryInputs==null)
                {
                    if(!allowRoot)throw Denied();
                    return await queryLookup.Options(catalogGuid,child.QuerySource,page,budget.Token,search);
                }
                // A missing parent never runs the lookup, even for an aggregate that might return a row.
                // Required SQL NULL is rejected by the bound engine; optional NULL verifies metadata only.
                if(child.QueryInputs.Any(i=>i.Value==null))
                {
                    await VerifyLookup(catalogGuid,child,lookup,queryLookup,budget.Token);
                    return new(page,false,Array.Empty<ReportParameterOption>());
                }
                return await queryLookup.BoundOptions(catalogGuid,child.QuerySource,child.QueryInputs,page,budget.Token,search);
            }
            return await lookup.Options(catalogGuid,child.Source??throw Denied(),page,budget.Token,search,child.Conditions);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

}
