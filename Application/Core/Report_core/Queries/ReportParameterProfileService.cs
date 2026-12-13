using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record ReportParameterProfileDto(Guid Guid,string Name,string DesignKind,Guid DesignGuid,ReportParameterDocument Document)
{
    public bool MetadataVerified=>false;
}
public sealed record ReportParameterTargetCatalog(string DesignKind,Guid DesignGuid,IReadOnlyList<ReportParameterTarget> Targets)
{
    public bool MetadataVerified=>false;
}
public sealed record ReportParameterProfileValidation(bool Valid)
{
    public bool MetadataVerified=>true;
}
public sealed record ReportParameterProfileItem(Guid Guid,string Name);
public sealed record ReportParameterProfilePage(int Page,bool HasMore,IReadOnlyList<ReportParameterProfileItem> Items);
public sealed record ReportParameterProfilePreview(Guid ProfileGuid,IReadOnlyList<CustomQueryVerifiedColumn> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,bool HasMore)
{
    public bool MetadataVerified=>true;
    public int PreviewLimit=>100;
}

// Opt-in immutable author profiles. The existing report-design preview services remain the execution boundary.
public sealed class ReportParameterProfileService(IApplicationDbContext db,CustomQueryDraftStore store,
    QueryReportDesignService queryDesigns,ComposedReportDesignService composedDesigns,
    ReportFieldPolicy policy,ExternalService external,IConfiguration configuration,ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private const int MaxDocumentLength=1_000_000;
    private static ServiceExeption Denied()=>new("تعریف پارامترهای گزارش در دسترس نیست یا با منابع طرح سازگار نیست.");

    private sealed record Scope(Guid Role,Guid Org);
    private sealed record Parent(string Kind,Guid Id,Guid Left,Guid? Right,Guid CatalogGuid,IReadOnlyList<ReportParameterTarget> Targets,IReadOnlyDictionary<Guid,CustomQueryDraftSnapshot> Snapshots);

    private async Task<Scope> RequireScope()
    {
        if(!configuration.GetValue<bool>("Report:EnableReportParameterProfiles")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||!await store.CanAuthor())throw Denied();
        var role=policy.Role;var org=await external.GetCurrentOrgLocation();
        if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
        return new(role.Value,org);
    }

    private async Task<Parent> ResolveParent(string kind,Guid id,CancellationToken ct)
    {
        if(id==Guid.Empty)throw Denied();
        if(kind=="query")
        {
            if(!configuration.GetValue<bool>("Report:EnableQueryReportDesigns"))throw Denied();
            var design=await db.QueryReportDesign.AsNoTracking().Include(x=>x.Revision).SingleOrDefaultAsync(x=>x.GUID==id,ct);
            if(design==null||design.Revision==null||design.RevisionGuid==Guid.Empty)throw Denied();
            var snapshot=await store.Read(design.Revision.QueryGuid,design.RevisionGuid,ct);
            return new(kind,id,id,null,snapshot.Draft.CatalogGuid,ReportParameterContract.SqlTargets(id,snapshot.RevisionGuid,snapshot.Draft),new Dictionary<Guid,CustomQueryDraftSnapshot>{{id,snapshot}});
        }
        if(kind!="composition")throw Denied();
        var opened=await composedDesigns.Open(id,ct);
        var definition=opened.Definition;
        if(definition.ContractVersion!=1||definition.Left==null||definition.Right==null||
            definition.Left.InstanceGuid==Guid.Empty||definition.Right.InstanceGuid==Guid.Empty||
            definition.Left.InstanceGuid==definition.Right.InstanceGuid)throw Denied();
        var targets=new List<ReportParameterTarget>();
        var snapshots=new Dictionary<Guid,CustomQueryDraftSnapshot>();
        Guid? catalogGuid=null;
        foreach(var source in new[]{definition.Left,definition.Right})
        {
            if(source.Kind=="table")
            {
                if(source.QueryGuid!=null||source.RevisionGuid!=null||source.TableGuid==null||source.TableGuid==Guid.Empty)throw Denied();
                continue;
            }
            if(source.Kind!="query"||source.TableGuid!=null||source.QueryGuid==null||source.QueryGuid==Guid.Empty||
                source.RevisionGuid==null||source.RevisionGuid==Guid.Empty)throw Denied();
            var snapshot=await store.Read(source.QueryGuid.Value,source.RevisionGuid.Value,ct);
            if(catalogGuid.HasValue&&catalogGuid.Value!=snapshot.Draft.CatalogGuid)throw Denied();
            catalogGuid=snapshot.Draft.CatalogGuid;
            var side=source.InstanceGuid==definition.Left.InstanceGuid?"منبع اول":"منبع دوم";
            targets.AddRange(ReportParameterContract.SqlTargets(source.InstanceGuid,snapshot.RevisionGuid,snapshot.Draft,side+" · "+snapshot.Draft.Title));
            snapshots.Add(source.InstanceGuid,snapshot);
        }
        return new(kind,id,definition.Left.InstanceGuid,definition.Right.InstanceGuid,catalogGuid??throw Denied(),targets,snapshots);
    }

    // Only saved metadata: does not establish live schema or SQL execution permission.
    public async Task<IReadOnlyList<ReportParameterTarget>> Targets(string kind,Guid designGuid,CancellationToken ct=default)
    {
        _=await RequireScope();
        return (await ResolveParent(kind,designGuid,ct)).Targets;
    }

    public async Task<ReportParameterTargetCatalog> DescribeTargets(string kind,Guid designGuid,CancellationToken ct=default)
        =>new(kind,designGuid,await Targets(kind,designGuid,ct));

    public async Task<ReportParameterFkSuggestionResult> ForeignKeySuggestions(string kind,Guid designGuid,ReportParameterBinding binding,CancellationToken ct=default)
    {
        if(!ReportParameterProfileHandler.FkSuggestionsEnabled(configuration)||binding==null||binding.Kind!="sql"||
            binding.DatasetGuid==Guid.Empty||binding.RevisionGuid==null||binding.FilterGuid!=null||binding.FieldGuid!=null||
            !CustomQueryDraftAnalyzer.ValidParameterName(binding.SqlParameter))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var scope=await RequireScope();
            var parent=await ResolveParent(kind,designGuid,budget.Token);
            var target=parent.Targets.SingleOrDefault(t=>t.Binding.DatasetGuid==binding.DatasetGuid&&
                t.Binding.RevisionGuid==binding.RevisionGuid&&string.Equals(t.Binding.SqlParameter,binding.SqlParameter,StringComparison.OrdinalIgnoreCase));
            if(target==null||target.System||!parent.Snapshots.TryGetValue(binding.DatasetGuid,out var snapshot)||
                snapshot.RevisionGuid!=binding.RevisionGuid)throw Denied();
            ReportParameterFkSuggestionResult Result(IReadOnlyList<ReportParameterLookupSuggestion> suggestions)
                =>new(kind,designGuid,target.Binding,suggestions);
            if(target.Type is not ("integer" or "identifier"))return Result(Array.Empty<ReportParameterLookupSuggestion>());
            var origin=LookupParameterOrigin.Find(snapshot.Draft,target.Binding.SqlParameter!);
            if(origin==null)return Result(Array.Empty<ReportParameterLookupSuggestion>());
            var tables=await db.Table.AsNoTracking().Where(t=>t.SqlDatabaseGUID==parent.CatalogGuid&&!t.IsDelete&&
                t.Schema==origin.Schema&&t.EnName==origin.Table).Take(2).ToListAsync(budget.Token);
            if(tables.Count!=1||tables[0].Schema!=origin.Schema||tables[0].EnName!=origin.Table)throw Denied();
            var table=tables[0];
            var fields=await policy.AllowedFields(scope.Role).Where(f=>f.TableGUID==table.GUID&&f.EnName==origin.Column)
                .Take(2).ToListAsync(budget.Token);
            if(fields.Count!=1||fields[0].EnName!=origin.Column)throw Denied();
            return Result(await lookup.SuggestForeignKeys(parent.CatalogGuid,new(table.GUID,fields[0].GUID,target.Type),budget.Token));
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    private static ReportParameterDocument Decode(string json)
    {
        if(string.IsNullOrEmpty(json)||json.Length>MaxDocumentLength)throw Denied();
        try
        {
            var document=JsonSerializer.Deserialize<ReportParameterDocument>(json,Json);
            if(document==null||document.ContractVersion!=1||document.Parameters==null||document.Parameters.Count is <1 or >100)throw Denied();
            return document;
        }
        catch(JsonException){throw Denied();}
    }

    private async Task<ReportParameterBindings> Bind(Parent parent,ReportParameterDocument document,IReadOnlyList<ReportParameterInput>? inputs,Guid org,CancellationToken ct)
    {
        var (bound,requirements)=ReportParameterContract.BindForProfile(document,parent.Targets,inputs,org);
        if(bound.FilterValues.Count!=0)throw Denied();
        if(requirements.Count==0)return bound;
        if(requirements.Any(r=>r.Conditions.Count>0)&&!configuration.GetValue<bool>("Report:EnableParameterCascades"))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            foreach(var requirement in requirements)
                await VerifyLookup(parent.CatalogGuid,requirement,budget.Token);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
        return bound;
    }

    private Task VerifyLookup(Guid catalogGuid,ParameterLookupRequirement requirement,CancellationToken ct)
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

    public async Task<QueryLookupInputCatalog> QuerySourceInputs(string kind,Guid designGuid,Guid queryGuid,Guid revisionGuid,CancellationToken ct=default)
    {
        _=await RequireScope();
        var parent=await ResolveParent(kind,designGuid,ct);
        return await queryLookup.Inputs(parent.CatalogGuid,queryGuid,revisionGuid,ct);
    }

    public async Task<CustomQueryVerifiedMetadata> BoundQuerySourceColumns(string kind,Guid designGuid,Guid queryGuid,Guid revisionGuid,
        IReadOnlyList<QueryLookupInput> sampleInputs,CancellationToken ct=default)
    {
        _=await RequireScope();
        var parent=await ResolveParent(kind,designGuid,ct);
        // Author samples are used for metadata only; no lookup rows are returned.
        return await queryLookup.BoundColumns(parent.CatalogGuid,queryGuid,revisionGuid,sampleInputs,ct);
    }

    public async Task<CustomQueryVerifiedMetadata> QuerySourceColumns(string kind,Guid designGuid,Guid queryGuid,Guid revisionGuid,CancellationToken ct=default)
    {
        _=await RequireScope();
        var parent=await ResolveParent(kind,designGuid,ct);
        return await queryLookup.Columns(parent.CatalogGuid,queryGuid,revisionGuid,ct);
    }

    public async Task<ReportParameterLookupPage> QueryOptions(string kind,Guid designGuid,ReportParameterQuerySource source,int page,CancellationToken ct=default,string? search=null)
    {
        _=await RequireScope();
        var parent=await ResolveParent(kind,designGuid,ct);
        return await queryLookup.Options(parent.CatalogGuid,source,page,ct,search);
    }

    public async Task<ReportParameterLookupPage> Options(string kind,Guid designGuid,ReportParameterTableSource source,int page,CancellationToken ct=default,string? search=null)
    {
        _=await RequireScope();
        var parent=await ResolveParent(kind,designGuid,ct);
        return await lookup.Options(parent.CatalogGuid,source,page,ct,search);
    }

    private async Task<ReportParameterLookupPage> DependentPage(Parent parent,ReportParameterDocument document,Guid parameterId,
        IReadOnlyList<ReportParameterInput>? inputs,int page,string? search,Guid org,CancellationToken ct)
    {
        if(page<1||page>ReportParameterLookupTypes.MaxPage)throw Denied();
        search=ReportParameterLookupTypes.NormalizeSearch(search);
        var requirements=ReportParameterContract.BindOptionContext(document,parent.Targets,parameterId,inputs,org);
        if(requirements.Any(r=>r.Conditions.Count>0)&&!configuration.GetValue<bool>("Report:EnableParameterCascades")||
            requirements.Any(r=>r.QueryInputs!=null)&&!ReportParameterQueryInputBinding.Enabled(configuration))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            foreach(var requirement in requirements.Take(requirements.Count-1))
                await VerifyLookup(parent.CatalogGuid,requirement,budget.Token);
            var child=requirements[^1];
            if(child.QuerySource!=null)
            {
                if(child.Source!=null||child.Conditions.Count!=0||child.QueryInputs==null)throw Denied();
                // A missing parent never runs the lookup, even for an aggregate that might return a row.
                // Required SQL NULL is rejected by the bound engine; optional NULL verifies metadata only.
                if(child.QueryInputs.Any(i=>i.Value==null))
                {
                    await VerifyLookup(parent.CatalogGuid,child,budget.Token);
                    return new(page,false,Array.Empty<ReportParameterOption>());
                }
                return await queryLookup.BoundOptions(parent.CatalogGuid,child.QuerySource,child.QueryInputs,page,budget.Token,search);
            }
            return await lookup.Options(parent.CatalogGuid,child.Source??throw Denied(),page,budget.Token,search,child.Conditions);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public async Task<ReportParameterLookupPage> DependentOptions(string kind,Guid designGuid,ReportParameterDocument document,
        Guid parameterId,IReadOnlyList<ReportParameterInput>? inputs,int page,CancellationToken ct=default,string? search=null)
    {
        var scope=await RequireScope();
        var parent=await ResolveParent(kind,designGuid,ct);
        // Draft context is not stored. Apply the same document-size limit as Create.
        var frozen=Decode(JsonSerializer.Serialize(document,Json));
        return await DependentPage(parent,frozen,parameterId,inputs,page,search,scope.Org,ct);
    }

    public async Task<ReportParameterLookupPage> SavedOptions(Guid profileGuid,Guid parameterId,int page,CancellationToken ct=default,string? search=null,
        IReadOnlyList<ReportParameterInput>? inputs=null)
    {
        var r=await Resolve(profileGuid,ct);
        var matches=r.Profile.Document.Parameters.Where(p=>p!=null&&p.Id==parameterId).ToArray();
        if(parameterId==Guid.Empty||matches.Length!=1)throw Denied();
        var p=matches[0];
        if(p.Cardinality!="single"||p.Presentation?.Control!="select"||p.Options==null||p.Options.Count!=0)throw Denied();
        if(p.ValueSource=="query")
        {
            if(p.TableSource!=null||!ReportParameterQueryLookupShape.Valid(p.QuerySource)||p.QuerySource!.Type!=p.Type||
                p.Dependencies?.Count>0)throw Denied();
            if(p.QueryBindings?.Count>0)
                return await DependentPage(r.Parent,r.Profile.Document,parameterId,inputs,page,search,r.Scope.Org,ct);
            if(inputs?.Count>0)throw Denied();
            return await queryLookup.Options(r.Parent.CatalogGuid,p.QuerySource,page,ct,search);
        }
        if(p.ValueSource!="table"||p.TableSource==null||p.TableSource.Type!=p.Type||p.QuerySource!=null||p.QueryBindings?.Count>0)throw Denied();
        // No fallback to unfiltered rows, even for an old client that omits the context.
        if(p.Dependencies?.Count>0)
            return await DependentPage(r.Parent,r.Profile.Document,parameterId,inputs,page,search,r.Scope.Org,ct);
        if(inputs?.Count>0)throw Denied();
        return await lookup.Options(r.Parent.CatalogGuid,p.TableSource,page,ct,search);
    }
    private static IReadOnlyDictionary<string,string?> Values(ReportParameterBindings bound,Guid dataset)
        =>bound.SqlValues.TryGetValue(dataset,out var values)?values:new Dictionary<string,string?>();
    private static CompositionRuntimeValues CompositionValues(Parent parent,ReportParameterBindings bound)
        =>new(Values(bound,parent.Left),Values(bound,parent.Right??throw Denied()));

    private async Task VerifyParent(Parent parent,ReportParameterBindings bound,CancellationToken ct)
    {
        if(parent.Kind=="query")_=await queryDesigns.Read(parent.Id,Values(bound,parent.Left),ct);
        else _=await composedDesigns.Read(parent.Id,CompositionValues(parent,bound),ct);
    }

    private static ReportParameterProfileDto Dto(ReportParameterProfile row,Parent parent,ReportParameterDocument document)
        =>new(row.GUID,row.Name,parent.Kind,parent.Id,document);

    private async Task<(Parent Parent,ReportParameterDocument Document,string Json)> Prepare(
        string kind,Guid designGuid,ReportParameterDocument document,IReadOnlyList<ReportParameterInput>? sampleInputs,Scope scope,CancellationToken ct)
    {
        if(document==null||document.Parameters==null||document.Parameters.Count is <1 or >100)throw Denied();
        var parent=await ResolveParent(kind,designGuid,ct);
        // Freeze the typed definition before validating. Sample inputs are never serialized.
        var json=JsonSerializer.Serialize(document,Json);
        var frozen=Decode(json);
        var bound=await Bind(parent,frozen,sampleInputs,scope.Org,ct);
        await VerifyParent(parent,bound,ct);
        return (parent,frozen,json);
    }

    public async Task<ReportParameterProfileValidation> Validate(string kind,Guid designGuid,ReportParameterDocument document,
        IReadOnlyList<ReportParameterInput>? sampleInputs,CancellationToken ct=default)
    {
        var scope=await RequireScope();
        _=await Prepare(kind,designGuid,document,sampleInputs,scope,ct);
        return new(true);
    }

    public async Task<ReportParameterProfileDto> Create(string name,string kind,Guid designGuid,ReportParameterDocument document,
        IReadOnlyList<ReportParameterInput>? sampleInputs,CancellationToken ct=default)
    {
        var scope=await RequireScope();
        if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>256)throw Denied();
        var (parent,frozen,json)=await Prepare(kind,designGuid,document,sampleInputs,scope,ct);
        var row=new ReportParameterProfile{Name=name.Trim(),OwnerRoleGuid=scope.Role,OrganizationGuid=scope.Org,
            QueryDesignGuid=kind=="query"?designGuid:null,ComposedDesignGuid=kind=="composition"?designGuid:null,
            DocumentJson=json,Created=DateTime.UtcNow};
        db.ReportParameterProfile.Add(row);
        try{await db.SaveChangesAsync(ct);}
        catch(DbUpdateException){throw Denied();}
        return Dto(row,parent,frozen);
    }

    private async Task<(ReportParameterProfileDto Profile,Parent Parent,Scope Scope)> Resolve(Guid id,CancellationToken ct)
    {
        var scope=await RequireScope();
        if(id==Guid.Empty)throw Denied();
        var row=await db.ReportParameterProfile.AsNoTracking().SingleOrDefaultAsync(x=>x.GUID==id&&
            x.OwnerRoleGuid==scope.Role&&x.OrganizationGuid==scope.Org,ct)??throw Denied();
        if(row.QueryDesignGuid.HasValue==row.ComposedDesignGuid.HasValue)throw Denied();
        var parent=await ResolveParent(row.QueryDesignGuid.HasValue?"query":"composition",
            row.QueryDesignGuid??row.ComposedDesignGuid!.Value,ct);
        return (Dto(row,parent,Decode(row.DocumentJson)),parent,scope);
    }

    public async Task<ReportParameterProfilePage> List(string kind,Guid designGuid,int page,CancellationToken ct=default)
    {
        var scope=await RequireScope();
        if(page<1||page>100000)throw Denied();
        var parent=await ResolveParent(kind,designGuid,ct);
        var query=db.ReportParameterProfile.AsNoTracking().Where(x=>x.OwnerRoleGuid==scope.Role&&x.OrganizationGuid==scope.Org);
        query=parent.Kind=="query"?query.Where(x=>x.QueryDesignGuid==parent.Id):query.Where(x=>x.ComposedDesignGuid==parent.Id);
        var rows=await query.OrderBy(x=>x.GUID).Skip((page-1)*50).Take(51)
            .Select(x=>new ReportParameterProfileItem(x.GUID,x.Name)).ToListAsync(ct);
        return new(page,rows.Count>50,rows.Take(50).ToArray());
    }

    public async Task<ReportParameterProfileDto> Open(Guid id,CancellationToken ct=default)
        =>(await Resolve(id,ct)).Profile;

    public async Task<ReportParameterProfilePreview> Preview(Guid id,IReadOnlyList<ReportParameterInput>? inputs,CancellationToken ct=default)
    {
        var r=await Resolve(id,ct);
        var bound=await Bind(r.Parent,r.Profile.Document,inputs,r.Scope.Org,ct);
        if(r.Parent.Kind=="query")
        {
            var result=await queryDesigns.Preview(r.Parent.Id,Values(bound,r.Parent.Left),ct);
            var columns=result.Design.SelectedOrdinals.Select((ordinal,index)=>result.Design.Columns[ordinal-1] with{Ordinal=index+1}).ToArray();
            return new(id,columns,result.Rows,result.HasMore);
        }
        var composed=await composedDesigns.Preview(r.Parent.Id,CompositionValues(r.Parent,bound),ct);
        return new(id,composed.Design.Columns,composed.Rows,composed.HasMore);
    }
}
