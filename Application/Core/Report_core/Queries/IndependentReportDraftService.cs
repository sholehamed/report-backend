using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentReportDraftTarget(Guid DatasetGuid,ReportParameterTarget Target);
public sealed record IndependentReportDraftDto(Guid DraftGuid,DateTimeOffset ExpiresAt,Guid CatalogGuid,
    IndependentDatasetManifest Manifest,IReadOnlyList<IndependentReportDraftTarget> Targets)
{
    public bool MetadataVerified=>false;
    public bool ExecutionAllowed=>false;
}
// Saved authoring metadata only; does not establish live schema or execution permission.
public sealed record IndependentReportSavedDefinition(Guid Guid,string Name,Guid CatalogGuid,
    IndependentDatasetManifest Manifest,IReadOnlyList<IndependentReportDraftTarget> Targets,
    ReportParameterDocument Parameters)
{
    public bool MetadataVerified=>false;
    public bool ExecutionAllowed=>false;
}
public sealed record IndependentReportDraftValidation(IReadOnlyList<IndependentDatasetSchema> Schemas)
{
    public bool MetadataVerified=>true;
    public bool ExecutionAllowed=>false;
}
public sealed record IndependentReportDraftSaved(Guid Guid,string Name,IReadOnlyList<IndependentDatasetSchema> Schemas)
{
    public bool MetadataVerified=>true;
    public bool ExecutionAllowed=>false;
}

// Internal authoring protocol. Clients can supply semantic references and parameter definitions,
// but never the trusted route map, owner scope or resolved target descriptors.
public sealed class IndependentReportDraftService(IndependentReportDraftRegistry registry,
    IndependentDatasetSourceResolver resolver,IndependentDatasetPreflight preflight,IndependentReportDesignStore store,
    CustomQueryDraftStore drafts,ReportFieldPolicy policy,ExternalService external,IConfiguration configuration,
    ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("پیش‌نویس گزارش در دسترس نیست یا با منابع طرح سازگار نیست.");

    private async Task<(Guid Role,Guid Org)> Scope()
    {
        if(!configuration.GetValue<bool>("Report:EnableIndependentDatasetDesigns")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||!await drafts.CanAuthor())throw Denied();
        var role=policy.Role;
        var org=await external.GetCurrentOrgLocation();
        if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
        return (role.Value,org);
    }

    private async Task<T> Run<T>(Func<(Guid Role,Guid Org),CancellationToken,Task<T>> action,CancellationToken ct)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            var scope=await Scope();
            return await action(scope,budget.Token);
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    private static T Freeze<T>(T value) where T:class
    {
        if(value==null)throw Denied();
        var json=JsonSerializer.Serialize(value,Json);
        if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
        return JsonSerializer.Deserialize<T>(json,Json)??throw Denied();
    }

    private static IReadOnlyList<IndependentReportDraftTarget> DescribeTargets(IndependentDatasetSourceResolution resolved)
    {
        var routes=resolved.TargetCatalog.Routes.ToDictionary(r=>r.TargetInstanceGuid);
        return Array.AsReadOnly(resolved.TargetCatalog.Targets.Select(t=>new IndependentReportDraftTarget(
            routes[t.Binding.DatasetGuid].DatasetGuid,t)).ToArray());
    }

    private static IndependentReportDraftDto Describe(IndependentReportDraftRegistry.Entry entry,IndependentDatasetSourceResolution resolved)
        =>new(entry.Id,entry.ExpiresAt,resolved.Identity.CatalogGuid,resolved.Identity.Manifest,DescribeTargets(resolved));

    // No sample values, output schemas, raw identity or route maps cross this boundary.
    public Task<IndependentReportSavedDefinition> SavedDefinition(Guid id,CancellationToken ct=default)
        =>Run(async(scope,token)=>
        {
            var saved=await store.ReadDefinition(id,token);
            if(saved.Row.OwnerRoleGuid!=scope.Role||saved.Row.OrganizationGuid!=scope.Org||
                saved.Parameters.ContractVersion!=1||saved.Parameters.Parameters==null||
                saved.Parameters.Parameters.Count>100)throw Denied();
            var source=await resolver.Reopen(saved.Identity,token);
            if(await Scope()!=scope)throw Denied();
            token.ThrowIfCancellationRequested();
            return new IndependentReportSavedDefinition(saved.Row.GUID,saved.Row.Name,source.Identity.CatalogGuid,
                source.Identity.Manifest,DescribeTargets(source),saved.Parameters);
        },ct);

    public Task<IndependentReportDraftDto> Capture(IndependentDatasetManifest manifest,CancellationToken ct=default)
        =>Run(async(scope,token)=>
        {
            var resolved=await resolver.Capture(IndependentDatasetContract.Freeze(manifest),token);
            if(await Scope()!=scope)throw Denied();
            token.ThrowIfCancellationRequested();
            var entry=registry.Capture(scope.Role,scope.Org,resolved.Identity);
            return Describe(entry,resolved);
        },ct);

    private async Task<(IndependentReportDraftRegistry.Entry Entry,IndependentDatasetSourceResolution Source)> Resolve(
        Guid id,(Guid Role,Guid Org) scope,CancellationToken token)
    {
        var entry=registry.Read(id,scope.Role,scope.Org);
        var source=await resolver.Reopen(entry.Identity,token);
        if(await Scope()!=scope)throw Denied();
        token.ThrowIfCancellationRequested();
        // Expiration/discard during source resolution is not an authorization grant.
        _=registry.Read(id,scope.Role,scope.Org);
        return (entry,source);
    }

    public Task<IndependentReportDraftDto> Read(Guid id,CancellationToken ct=default)
        =>Run(async(scope,token)=>
        {
            var resolved=await Resolve(id,scope,token);
            return Describe(resolved.Entry,resolved.Source);
        },ct);

    public Task<bool> Discard(Guid id,CancellationToken ct=default)
        =>Run((scope,token)=>
        {
            token.ThrowIfCancellationRequested();
            registry.Discard(id,scope.Role,scope.Org);
            return Task.FromResult(true);
        },ct);

    public Task<IndependentReportDraftValidation> Validate(Guid id,ReportParameterDocument document,
        IReadOnlyList<ReportParameterInput>? samples,CancellationToken ct=default)
        =>Run(async(scope,token)=>
        {
            if(document?.Parameters==null||document.Parameters.Count>100||samples?.Count>100)throw Denied();
            var frozen=Freeze(document);
            var inputs=samples==null?null:Freeze(samples.ToArray());
            var resolved=await Resolve(id,scope,token);
            var verified=await preflight.Verify(resolved.Entry.Identity,frozen,inputs,token);
            if(await Scope()!=scope)throw Denied();
            _=registry.Read(id,scope.Role,scope.Org);
            token.ThrowIfCancellationRequested();
            return new IndependentReportDraftValidation(verified.Schemas);
        },ct);

    public Task<IndependentReportDraftSaved> Create(Guid id,string name,ReportParameterDocument document,
        IReadOnlyList<ReportParameterInput>? samples,CancellationToken ct=default)
        =>Run(async(scope,token)=>
        {
            if(document?.Parameters==null||document.Parameters.Count>100||samples?.Count>100)throw Denied();
            var frozen=Freeze(document);
            var inputs=samples==null?null:Freeze(samples.ToArray());
            var resolved=await Resolve(id,scope,token);
            // Once admitted, the existing atomic store operation owns its completion.
            // Do not report a post-commit expiry as a failed write.
            var saved=await store.Create(name,resolved.Entry.Identity,frozen,inputs,token);
            return new IndependentReportDraftSaved(saved.Guid,saved.Name,saved.Schemas);
        },ct);

    private void RequireQueryLookup(bool bound)
    {
        if(!configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups")||
            !configuration.GetValue<bool>("Report:EnableReportParameterProfiles")||
            !ReportParameterQueryLookupShape.Enabled(configuration)||
            bound&&!ReportParameterQueryInputBinding.Enabled(configuration))throw Denied();
    }

    private Task<T> QueryMetadata<T>(Guid id,bool bound,Func<Guid,CancellationToken,Task<T>> inspect,CancellationToken ct)
        =>Run(async(scope,token)=>
        {
            RequireQueryLookup(bound);
            var resolved=await Resolve(id,scope,token);
            var result=await inspect(resolved.Source.Identity.CatalogGuid,token);
            var refreshed=await Resolve(id,scope,token);
            RequireQueryLookup(bound);
            if(!refreshed.Source.TargetCatalog.Targets.SequenceEqual(resolved.Source.TargetCatalog.Targets))throw Denied();
            token.ThrowIfCancellationRequested();
            return result;
        },ct);

    public Task<QueryLookupInputCatalog> QuerySourceInputs(Guid id,Guid queryGuid,Guid revisionGuid,CancellationToken ct=default)
        =>QueryMetadata(id,true,(catalog,token)=>queryLookup.Inputs(catalog,queryGuid,revisionGuid,token),ct);

    public Task<CustomQueryVerifiedMetadata> QuerySourceColumns(Guid id,Guid queryGuid,Guid revisionGuid,CancellationToken ct=default)
        =>QueryMetadata(id,false,(catalog,token)=>queryLookup.Columns(catalog,queryGuid,revisionGuid,token),ct);

    public Task<CustomQueryVerifiedMetadata> BoundQuerySourceColumns(Guid id,Guid queryGuid,Guid revisionGuid,
        IReadOnlyList<QueryLookupInput> sampleInputs,CancellationToken ct=default)
        =>QueryMetadata(id,true,(catalog,token)=>
        {
            if(sampleInputs==null||sampleInputs.Count>8)throw Denied();
            return queryLookup.BoundColumns(catalog,queryGuid,revisionGuid,Freeze(sampleInputs.ToArray()),token);
        },ct);

    public Task<ReportParameterLookupPage> Options(Guid id,ReportParameterDocument document,Guid parameterId,int page,
        IReadOnlyList<ReportParameterInput>? supplied=null,string? search=null,CancellationToken ct=default)
        =>Run(async(scope,token)=>
        {
            if(!configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups")||
                !configuration.GetValue<bool>("Report:EnableReportParameterProfiles")||
                document?.Parameters==null||document.Parameters.Count>100||supplied?.Count>100)throw Denied();
            var frozen=Freeze(document);
            var inputs=supplied==null?null:Freeze(supplied.ToArray());
            var resolved=await Resolve(id,scope,token);
            var source=resolved.Source;
            var result=await ReportParameterLookupBinding.Options(source.Identity.CatalogGuid,source.TargetCatalog.Targets,
                frozen,parameterId,inputs,page,search,scope.Org,configuration,lookup,queryLookup,token,allowRoot:true);
            var refreshed=await Resolve(id,scope,token);
            if(!refreshed.Source.TargetCatalog.Targets.SequenceEqual(source.TargetCatalog.Targets)||
                !configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups")||
                !configuration.GetValue<bool>("Report:EnableReportParameterProfiles"))throw Denied();
            return result;
        },ct);
}
