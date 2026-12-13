using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record ReportParameterQuerySource(Guid QueryGuid,Guid RevisionGuid,int ValueOrdinal,string Type,int? DisplayOrdinal=null);
public sealed record ResolvedParameterQuerySource(CustomQueryDraft Draft,Table Registered,IReadOnlyCollection<Field> Allowed,
    string CatalogName,Guid Organization,ReportParameterQuerySource Source,IReadOnlyDictionary<string,string?>? BoundValues=null);

public interface IReportParameterQueryLookupVerifier
{
    Task<ReportParameterLookupPage> QueryOptions(ResolvedParameterQuerySource source,int page,string? search,CancellationToken ct);
    Task VerifyQueryValues(ResolvedParameterQuerySource source,IReadOnlyList<string> values,CancellationToken ct);
}

// Trusted parent values only. A later profile layer will resolve semantic graph edges.
public sealed record QueryLookupInput(string Name,string Type,string? Value);
public sealed record QueryLookupInputDeclaration(string Name,string Label,string Type,bool Required);
public sealed record QueryLookupInputCatalog(Guid QueryGuid,Guid RevisionGuid,IReadOnlyList<QueryLookupInputDeclaration> Inputs)
{
    public bool MetadataVerified=>false;
    public bool ExecutionAllowed=>false;
}

public static class ReportParameterQueryInputBinding
{
    private static ServiceExeption Denied()=>new("ورودی کوئری منبع مقادیر معتبر نیست.");

    public static bool Enabled(IConfiguration configuration)
        =>ReportParameterQueryLookupShape.Enabled(configuration)&&configuration.GetValue<bool>("Report:EnableParameterQueryInputBindings");

    public static IReadOnlyDictionary<string,string?> Bind(CustomQueryDraft draft,IReadOnlyList<QueryLookupInput> inputs)
    {
        if(draft==null||inputs==null||inputs.Count>8||!CustomQueryDraftAnalyzer.Analyze(draft).StructurallyValid)throw Denied();
        var user=draft.Parameters.Where(p=>p.Source=="user").ToDictionary(p=>p.Name,StringComparer.OrdinalIgnoreCase);
        if(user.Count!=inputs.Count)throw Denied();
        var values=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        foreach(var input in inputs)
        {
            if(input==null||!CustomQueryDraftAnalyzer.ValidParameterName(input.Name)||
                !user.TryGetValue(input.Name,out var parameter)||parameter.Type!=input.Type||
                !values.TryAdd(parameter.Name,input.Value))throw Denied();
            _=ReportParameterScalar.Parse(parameter.Type,parameter.Required,input.Value);
        }
        return values;
    }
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
// Existing public profile paths accept only parameterless or server-system-only pinned queries.
public sealed class ReportParameterQueryLookup(CustomQueryMetadataService metadata,IConfiguration configuration,
    IReportParameterQueryLookupVerifier verifier)
{
    private static ServiceExeption Denied()=>new("منبع کوئری مقادیر پارامتر در دسترس نیست یا ساختار آن معتبر نیست.");

    private async Task<CustomQueryMetadataService.Resolved> ResolveRevision(Guid catalogGuid,Guid queryGuid,Guid revisionGuid,CancellationToken ct,bool bound=false)
    {
        if(catalogGuid==Guid.Empty||!ReportParameterQueryLookupShape.Enabled(configuration)||queryGuid==Guid.Empty||revisionGuid==Guid.Empty)
            throw Denied();
        var resolved=await metadata.Resolve(queryGuid,revisionGuid,new Dictionary<string,string?>(),ct);
        if(resolved.Snapshot.Draft.CatalogGuid!=catalogGuid||(!bound&&resolved.Snapshot.Draft.Parameters.Any(p=>p.Source!="system"))||
            resolved.Registered.IsDelete)throw Denied();
        return resolved;
    }

    private async Task<ResolvedParameterQuerySource> Resolve(Guid catalogGuid,ReportParameterQuerySource source,CancellationToken ct)
    {
        if(!ReportParameterQueryLookupShape.Valid(source))throw Denied();
        var resolved=await ResolveRevision(catalogGuid,source.QueryGuid,source.RevisionGuid,ct);
        return new(resolved.Snapshot.Draft,resolved.Registered,resolved.Allowed,resolved.Catalog,resolved.Organization,source);
    }

    private async Task<(CustomQueryMetadataService.Resolved Revision,IReadOnlyDictionary<string,string?> Values)> ResolveBoundRevision(
        Guid catalogGuid,Guid queryGuid,Guid revisionGuid,IReadOnlyList<QueryLookupInput> inputs,CancellationToken ct)
    {
        if(!ReportParameterQueryInputBinding.Enabled(configuration))throw Denied();
        var revision=await ResolveRevision(catalogGuid,queryGuid,revisionGuid,ct,bound:true);
        return (revision,ReportParameterQueryInputBinding.Bind(revision.Snapshot.Draft,inputs));
    }

    private async Task<ResolvedParameterQuerySource> ResolveBound(Guid catalogGuid,ReportParameterQuerySource source,
        IReadOnlyList<QueryLookupInput> inputs,CancellationToken ct)
    {
        if(!ReportParameterQueryLookupShape.Valid(source))throw Denied();
        var (r,values)=await ResolveBoundRevision(catalogGuid,source.QueryGuid,source.RevisionGuid,inputs,ct);
        return new(r.Snapshot.Draft,r.Registered,r.Allowed,r.Catalog,r.Organization,source,values);
    }

    public async Task<QueryLookupInputCatalog> Inputs(Guid catalogGuid,Guid queryGuid,Guid revisionGuid,CancellationToken ct=default)
    {
        if(!ReportParameterQueryInputBinding.Enabled(configuration))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var revision=await ResolveRevision(catalogGuid,queryGuid,revisionGuid,budget.Token,bound:true);
            var inputs=revision.Snapshot.Draft.Parameters.Where(p=>p.Source=="user").ToArray();
            if(inputs.Length>8)throw Denied();
            return new(queryGuid,revisionGuid,inputs.Select(p=>new QueryLookupInputDeclaration(p.Name,p.Label,p.Type,p.Required)).ToArray());
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public async Task<CustomQueryVerifiedMetadata> BoundColumns(Guid catalogGuid,Guid queryGuid,Guid revisionGuid,
        IReadOnlyList<QueryLookupInput> inputs,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var (revision,values)=await ResolveBoundRevision(catalogGuid,queryGuid,revisionGuid,inputs,budget.Token);
            var columns=await metadata.VerifyResolved(revision,values,budget.Token);
            return new(queryGuid,revisionGuid,columns);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public async Task<ReportParameterLookupPage> BoundOptions(Guid catalogGuid,ReportParameterQuerySource source,
        IReadOnlyList<QueryLookupInput> inputs,int page=1,CancellationToken ct=default,string? search=null)
    {
        if(page<1||page>ReportParameterLookupTypes.MaxPage)throw Denied();
        search=ReportParameterLookupTypes.NormalizeSearch(search);
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var resolved=await ResolveBound(catalogGuid,source,inputs,budget.Token);
            return await verifier.QueryOptions(resolved,page,search,budget.Token);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public async Task VerifyBoundValues(Guid catalogGuid,ReportParameterQuerySource source,IReadOnlyList<QueryLookupInput> inputs,
        IReadOnlyList<string> values,CancellationToken ct=default)
    {
        if(values==null||values.Count>2)throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var resolved=await ResolveBound(catalogGuid,source,inputs,budget.Token);
            foreach(var value in values)_=ReportParameterScalar.Parse(source.Type,true,value);
            await verifier.VerifyQueryValues(resolved,values,budget.Token);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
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
