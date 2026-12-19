using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentReportDesignItem(Guid Guid,string Name);
public sealed record IndependentReportDesignPage(int Page,bool HasMore,IReadOnlyList<IndependentReportDesignItem> Items);
public sealed record IndependentReportDesignDto(Guid Guid,string Name,IndependentDatasetIdentity Identity,
    ReportParameterDocument Parameters,IReadOnlyList<IndependentDatasetSchema> Schemas)
{
    public bool MetadataVerified=>true;
    public bool ExecutionAllowed=>false;
}

// Internal authoring store. Create receives a server-owned captured identity, never an HTTP DTO.
// Open requires typed samples when required parameters lack defaults. Neither operation returns data rows.
public sealed class IndependentReportDesignStore(IApplicationDbContext db,IndependentDatasetPreflight preflight,
    CustomQueryDraftStore drafts,ReportFieldPolicy policy,ExternalService external,IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private const int MaxDocumentBytes=1_000_000;
    private static ServiceExeption Denied()=>new("طرح مجموعه داده‌های مستقل در دسترس نیست یا ساختار آن تغییر کرده است.");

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

    private static string Encode<T>(T value)
    {
        var json=JsonSerializer.Serialize(value,Json);
        if(Encoding.UTF8.GetByteCount(json)>MaxDocumentBytes)throw Denied();
        return json;
    }

    private static T Decode<T>(string json) where T:class
    {
        if(string.IsNullOrWhiteSpace(json)||Encoding.UTF8.GetByteCount(json)>MaxDocumentBytes)throw Denied();
        return JsonSerializer.Deserialize<T>(json,Json)??throw Denied();
    }

    private static void RequireDocumentSize(params string[] documents)
    {
        if(documents.Sum(d=>(long)Encoding.UTF8.GetByteCount(d))>MaxDocumentBytes)throw Denied();
    }

    private static string Name(string name)
    {
        if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>256||name.Any(char.IsControl))throw Denied();
        return name.Trim();
    }

    private static void RequireSchema(IndependentDatasetManifest manifest,IReadOnlyList<IndependentDatasetSchema> schemas)
    {
        if(schemas==null||schemas.Count!=manifest.Datasets.Count)throw Denied();
        for(var i=0;i<schemas.Count;i++)
        {
            var schema=schemas[i];
            if(schema==null||schema.DatasetGuid!=manifest.Datasets[i].DatasetGuid||schema.Columns==null||
                schema.Columns.Count is <1 or >64||
                schema.Columns.Where((c,n)=>c==null||c.Ordinal!=n+1||string.IsNullOrWhiteSpace(c.Label)||
                    string.IsNullOrWhiteSpace(c.SqlTypeName)).Any())throw Denied();
        }
    }

    private static bool SameSchema(IReadOnlyList<IndependentDatasetSchema> saved,IReadOnlyList<IndependentDatasetSchema> current)
        =>saved.Count==current.Count&&saved.Zip(current).All(pair=>
            pair.First.DatasetGuid==pair.Second.DatasetGuid&&pair.First.Columns.SequenceEqual(pair.Second.Columns));

    public async Task<IndependentReportDesignDto> Create(string name,IndependentDatasetIdentity identity,
        ReportParameterDocument parameters,IReadOnlyList<ReportParameterInput>? sampleInputs,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            name=Name(name);
            if(identity==null||parameters==null||parameters.Parameters==null||parameters.Parameters.Count>100||
                sampleInputs?.Count>100)throw Denied();
            // The same frozen parameter definition is both verified and persisted. Runtime samples are not stored.
            var parameterJson=Encode(parameters);
            var frozen=Decode<ReportParameterDocument>(parameterJson);
            var frozenIdentity=Decode<IndependentDatasetIdentity>(Encode(identity));
            var samples=sampleInputs==null?null:Decode<ReportParameterInput[]>(Encode(sampleInputs));
            var scope=await Scope();
            var verified=await preflight.Verify(frozenIdentity,frozen,samples,token);
            var manifest=verified.Identity.Manifest;
            RequireSchema(manifest,verified.Schemas);
            var identityJson=Encode(verified.Identity);
            var schemaJson=Encode(verified.Schemas);
            RequireDocumentSize(identityJson,parameterJson,schemaJson);
            if(await Scope()!=scope)throw Denied();
            token.ThrowIfCancellationRequested();
            var row=new IndependentReportDesign{Name=name,OwnerRoleGuid=scope.Role,OrganizationGuid=scope.Org,
                CatalogGuid=verified.Identity.CatalogGuid,IdentityJson=identityJson,ParameterJson=parameterJson,
                SchemaJson=schemaJson,Created=DateTime.UtcNow};
            var references=manifest.Datasets.Select((d,i)=>new IndependentReportDataset{
                ReportDesignGuid=row.GUID,DatasetGuid=d.DatasetGuid,Position=i,Created=row.Created,
                QueryDesignGuid=d.SourceKind=="query"?d.DesignGuid:null,
                ComposedDesignGuid=d.SourceKind=="composition"?d.DesignGuid:null}).ToArray();
            db.IndependentReportDesign.Add(row);
            db.IndependentReportDataset.AddRange(references);
            try
            {
                // One relational SaveChanges: EF atomically commits the parent and all references.
                await db.SaveChangesAsync(token);
            }
            catch(Exception ex) when(ex is DbUpdateException or OperationCanceledException)
            {
                // Do not leave failed/canceled inserts tracked for a subsequent SaveChanges.
                foreach(var reference in references)db.IndependentReportDataset.Entry(reference).State=EntityState.Detached;
                db.IndependentReportDesign.Entry(row).State=EntityState.Detached;
                if(ex is OperationCanceledException)throw;
                throw Denied();
            }
            return new(row.GUID,row.Name,verified.Identity,frozen,verified.Schemas);
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    // The shared report list and the existing independent list must use identical authorization.
    internal async Task<(Guid Role,Guid Org)?> TryInventoryScope()
    {
        try{return await Scope();}
        catch(ServiceExeption){return null;}
    }

    internal IQueryable<IndependentReportDesign> Inventory((Guid Role,Guid Org) scope)
    {
        var fields=policy.AllowedFields(scope.Role);
        return db.IndependentReportDesign.AsNoTracking().Where(d=>d.OwnerRoleGuid==scope.Role&&d.OrganizationGuid==scope.Org&&
            db.SqlDatabase.Any(c=>c.GUID==d.CatalogGuid&&!c.IsDelete)&&fields.Any(f=>f.Table.SqlDatabaseGUID==d.CatalogGuid));
    }

    // Scoped authoring inventory only. Listing is not live metadata verification or permission to execute.
    public async Task<IndependentReportDesignPage> List(int page,CancellationToken ct=default)
    {
        if(page<1||page>100000)throw Denied();
        var scope=await Scope();
        var rows=await Inventory(scope)
            .OrderBy(d=>d.GUID).Skip((page-1)*50).Take(51)
            .Select(d=>new IndependentReportDesignItem(d.GUID,d.Name)).ToListAsync(ct);
        ct.ThrowIfCancellationRequested();
        if(await Scope()!=scope)throw Denied();
        return new(page,rows.Count>50,rows.Take(50).ToArray());
    }

    public async Task<IndependentReportDesignDto> Open(Guid id,IReadOnlyList<ReportParameterInput>? sampleInputs,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if(id==Guid.Empty)throw Denied();
            var scope=await Scope();
            var saved=await ReadStored(id,scope,token);
            var row=saved.Row;var identity=saved.Identity;var parameters=saved.Parameters;var schemas=saved.Schemas;
            var verified=await preflight.Verify(identity,parameters,sampleInputs,token);
            if(!SameSchema(schemas,verified.Schemas)||await Scope()!=scope)throw Denied();
            token.ThrowIfCancellationRequested();
            return new(row.GUID,row.Name,verified.Identity,parameters,verified.Schemas);
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    internal sealed record StoredDefinition(IndependentReportDesign Row,IndependentDatasetIdentity Identity,
        ReportParameterDocument Parameters,IReadOnlyList<IndependentDatasetSchema> Schemas);

    private async Task<StoredDefinition> ReadStored(Guid id,(Guid Role,Guid Org) scope,CancellationToken token)
    {
        if(id==Guid.Empty)throw Denied();
        var row=await db.IndependentReportDesign.AsNoTracking().SingleOrDefaultAsync(d=>d.GUID==id&&
            d.OwnerRoleGuid==scope.Role&&d.OrganizationGuid==scope.Org,token)??throw Denied();
        if(Name(row.Name)!=row.Name||row.CatalogGuid==Guid.Empty)throw Denied();
        var identity=Decode<IndependentDatasetIdentity>(row.IdentityJson);
        var parameters=Decode<ReportParameterDocument>(row.ParameterJson);
        var schemas=Decode<IndependentDatasetSchema[]>(row.SchemaJson);
        RequireDocumentSize(row.IdentityJson,row.ParameterJson,row.SchemaJson);
        if(identity.ContractVersion!=IndependentDatasetContract.Version||identity.CatalogGuid!=row.CatalogGuid)throw Denied();
        var manifest=IndependentDatasetContract.Freeze(identity.Manifest);
        RequireSchema(manifest,schemas);
        var references=await db.IndependentReportDataset.AsNoTracking().Where(r=>r.ReportDesignGuid==id)
            .OrderBy(r=>r.Position).Take(IndependentDatasetContract.MaxDatasets+1).ToArrayAsync(token);
        if(references.Length!=manifest.Datasets.Count)throw Denied();
        for(var i=0;i<references.Length;i++)
        {
            var d=manifest.Datasets[i];var r=references[i];
            if(r.DatasetGuid!=d.DatasetGuid||r.Position!=i||
                r.QueryDesignGuid!=(d.SourceKind=="query"?d.DesignGuid:(Guid?)null)||
                r.ComposedDesignGuid!=(d.SourceKind=="composition"?d.DesignGuid:(Guid?)null))throw Denied();
        }
        return new(row,identity with{Manifest=manifest},parameters,schemas);
    }

    // Internal only: validates relational identity and ownership, not live SQL schema.
    // The caller must freshly resolve source permissions before using this definition.
    internal async Task<StoredDefinition> ReadDefinition(Guid id,CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var scope=await Scope();
            var saved=await ReadStored(id,scope,ct);
            if(await Scope()!=scope)throw Denied();
            ct.ThrowIfCancellationRequested();
            return saved;
        }
        catch(JsonException){throw Denied();}
    }
}
