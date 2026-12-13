using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record ReportParameterQuerySource(Guid QueryGuid,Guid RevisionGuid,int ValueOrdinal,string Type,int? DisplayOrdinal=null);
public sealed record ResolvedParameterQuerySource(CustomQueryDraft Draft,Table Registered,IReadOnlyCollection<Field> Allowed,
    string CatalogName,Guid Organization,ReportParameterQuerySource Source);

public interface IReportParameterQueryLookupVerifier
{
    Task<ReportParameterLookupPage> QueryOptions(ResolvedParameterQuerySource source,int page,string? search,CancellationToken ct);
    Task VerifyQueryValues(ResolvedParameterQuerySource source,IReadOnlyList<string> values,CancellationToken ct);
}

public static class ReportParameterQueryLookupShape
{
    public static bool Valid(ReportParameterQuerySource? source)
        =>source!=null&&source.QueryGuid!=Guid.Empty&&source.RevisionGuid!=Guid.Empty&&
            source.ValueOrdinal is >=1 and <=256&&ReportParameterLookupTypes.Supported(source.Type)&&
            (!source.DisplayOrdinal.HasValue||source.DisplayOrdinal.Value is >=1 and <=256&&source.DisplayOrdinal.Value!=source.ValueOrdinal);

    public static bool Enabled(IConfiguration configuration)
        =>configuration.GetValue<bool>("Report:EnableParameterQueryLookups")&&
            configuration.GetValue<bool>("Report:EnableReportParameterProfiles")&&
            configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")&&
            configuration.GetValue<bool>("Report:EnableCustomQueryPreview");
}

// Internal service: the owning catalog is derived from the report by its caller.
// This phase accepts only parameterless or server-system-only pinned queries.
public sealed class ReportParameterQueryLookup(CustomQueryMetadataService metadata,IConfiguration configuration,
    IReportParameterQueryLookupVerifier verifier)
{
    private static ServiceExeption Denied()=>new("منبع کوئری مقادیر پارامتر در دسترس نیست یا ساختار آن معتبر نیست.");

    private async Task<CustomQueryMetadataService.Resolved> ResolveRevision(Guid catalogGuid,Guid queryGuid,Guid revisionGuid,CancellationToken ct)
    {
        if(catalogGuid==Guid.Empty||!ReportParameterQueryLookupShape.Enabled(configuration)||queryGuid==Guid.Empty||revisionGuid==Guid.Empty)
            throw Denied();
        var resolved=await metadata.Resolve(queryGuid,revisionGuid,new Dictionary<string,string?>(),ct);
        if(resolved.Snapshot.Draft.CatalogGuid!=catalogGuid||resolved.Snapshot.Draft.Parameters.Any(p=>p.Source!="system")||
            resolved.Registered.IsDelete)throw Denied();
        return resolved;
    }

    private async Task<ResolvedParameterQuerySource> Resolve(Guid catalogGuid,ReportParameterQuerySource source,CancellationToken ct)
    {
        if(!ReportParameterQueryLookupShape.Valid(source))throw Denied();
        var resolved=await ResolveRevision(catalogGuid,source.QueryGuid,source.RevisionGuid,ct);
        return new(resolved.Snapshot.Draft,resolved.Registered,resolved.Allowed,resolved.Catalog,resolved.Organization,source);
    }

    public async Task<CustomQueryVerifiedMetadata> Columns(Guid catalogGuid,Guid queryGuid,Guid revisionGuid,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var resolved=await ResolveRevision(catalogGuid,queryGuid,revisionGuid,budget.Token);
            var columns=await metadata.VerifyResolved(resolved,new Dictionary<string,string?>(),budget.Token);
            return new(queryGuid,revisionGuid,columns);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    
    }

    public async Task<ReportParameterLookupPage> Options(Guid catalogGuid,ReportParameterQuerySource source,int page=1,
        CancellationToken ct=default,string? search=null)
    {
        if(page<1||page>ReportParameterLookupTypes.MaxPage)throw Denied();
        search=ReportParameterLookupTypes.NormalizeSearch(search);
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            return await verifier.QueryOptions(await Resolve(catalogGuid,source,budget.Token),page,search,budget.Token);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public async Task VerifyValues(Guid catalogGuid,ReportParameterQuerySource source,IReadOnlyList<string> values,CancellationToken ct=default)
    {
        if(values==null||values.Count>2)throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            var resolved=await Resolve(catalogGuid,source,budget.Token);
            foreach(var value in values)_=ReportParameterScalar.Parse(source.Type,true,value);
            await verifier.VerifyQueryValues(resolved,values,budget.Token);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
}
