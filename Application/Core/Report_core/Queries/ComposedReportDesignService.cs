using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record CompositionSourceDefinition(Guid InstanceGuid,string Kind,Guid? TableGuid,Guid? QueryGuid,Guid? RevisionGuid,
    IReadOnlyList<Guid> FieldGuids);
public sealed record CompositionDefinition(int ContractVersion,CompositionSourceDefinition Left,CompositionSourceDefinition Right,
    string JoinKind,IReadOnlyList<DatasetJoinKey> Keys,IReadOnlyList<DatasetColumnRef> Projection);
public sealed record CompositionRuntimeValues(IReadOnlyDictionary<string,string?> Left,IReadOnlyDictionary<string,string?> Right);
public sealed record ComposedReportDesignDto(Guid Guid,string Name,CompositionDefinition Definition,IReadOnlyList<CustomQueryVerifiedColumn> Columns)
{
    public string SourceKind=>"composition";
    public bool RuntimeAvailable=>false;
}
public sealed record ComposedReportDesignPreview(ComposedReportDesignDto Design,IReadOnlyList<IReadOnlyList<string?>> Rows,bool HasMore)
{
    public int PreviewLimit=>100;
}

public sealed record ComposedReportDesignCompleteData(ComposedReportDesignDto Design,IReadOnlyList<IReadOnlyList<string?>> Rows);

// Immutable author design; no runtime values, source SQL, or preview rows are persisted.
public sealed class ComposedReportDesignService(IApplicationDbContext db,CustomQueryCompositionService composition,
    CustomQueryDraftStore store,ReportFieldPolicy policy,ExternalService external,IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("طرح ترکیبی گزارش در دسترس نیست یا ساختار آن تغییر کرده است.");

    private async Task<(Guid Role,Guid Org)> Scope()
    {
        if(!configuration.GetValue<bool>("Report:EnableComposedReportDesigns")||
            !configuration.GetValue<bool>("Report:EnableComposedQueryPreview")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||
            !await store.CanAuthor())throw Denied();
        var role=policy.Role;var org=await external.GetCurrentOrgLocation();
        if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
        return (role.Value,org);
    }

    private static CompositionPreviewRequest Bind(CompositionDefinition definition,CompositionRuntimeValues values)
    {
        if(definition==null||definition.ContractVersion!=1||definition.Left==null||definition.Right==null||
            values==null||values.Left==null||values.Right==null||definition.Keys==null||definition.Projection==null)throw Denied();
        CompositionSourceRef Source(CompositionSourceDefinition source,IReadOnlyDictionary<string,string?> runtime)
        {
            if(source.FieldGuids==null||source.InstanceGuid==Guid.Empty||source.Kind is not ("query" or "table"))throw Denied();
            return new(source.InstanceGuid,source.Kind,source.TableGuid,source.QueryGuid,source.RevisionGuid,
                source.FieldGuids.ToArray(),new Dictionary<string,string?>(runtime));
        }
        return new(Source(definition.Left,values.Left),Source(definition.Right,values.Right),definition.JoinKind,
            definition.Keys.ToArray(),definition.Projection.ToArray());
    }

    private static CompositionDefinition Freeze(CompositionPreviewRequest request)
    {
        static CompositionSourceDefinition Source(CompositionSourceRef source)
            =>new(source.InstanceGuid,source.Kind,source.TableGuid,source.QueryGuid,source.RevisionGuid,source.FieldGuids.ToArray());
        return new(1,Source(request.Left),Source(request.Right),request.JoinKind,request.Keys.ToArray(),request.Projection.ToArray());
    }

    private static bool ValidSchema(IReadOnlyList<CustomQueryVerifiedColumn>? columns,int projectionCount)
        =>columns!=null&&columns.Count==projectionCount&&columns.Count is >=1 and <=64&&
            columns.Select((c,i)=>c!=null&&c.Ordinal==i+1&&!string.IsNullOrWhiteSpace(c.Label)&&
                !string.IsNullOrWhiteSpace(c.SqlTypeName)).All(x=>x);

    public async Task<ComposedReportDesignDto> Create(string name,CompositionDefinition definition,CompositionRuntimeValues values,CancellationToken ct=default)
    {
        var scope=await Scope();
        if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>256)throw Denied();
        var request=Bind(definition,values);
        var frozen=Freeze(request);
        var columns=(await composition.Verify(request,ct)).ToArray();
        if(!ValidSchema(columns,frozen.Projection.Count))throw Denied();
        var entity=new ComposedReportDesign{Name=name.Trim(),OwnerRoleGuid=scope.Role,OrganizationGuid=scope.Org,
            LeftTableGuid=frozen.Left.TableGuid,RightTableGuid=frozen.Right.TableGuid,
            LeftRevisionGuid=frozen.Left.RevisionGuid,RightRevisionGuid=frozen.Right.RevisionGuid,
            DefinitionJson=JsonSerializer.Serialize(frozen,Json),SchemaJson=JsonSerializer.Serialize(columns,Json),Created=DateTime.UtcNow};
        db.ComposedReportDesign.Add(entity);
        try{await db.SaveChangesAsync(ct);}
        catch(DbUpdateException){throw Denied();}
        return new(entity.GUID,entity.Name,frozen,columns);
    }

    public async Task<ComposedDesignPage> List(int page,CancellationToken ct=default)
    {
        var scope=await Scope();
        if(page<1||page>100000)throw Denied();
        var rows=await db.ComposedReportDesign.AsNoTracking().Where(d=>d.OwnerRoleGuid==scope.Role&&d.OrganizationGuid==scope.Org)
            .OrderBy(d=>d.GUID).Skip((page-1)*50).Take(51)
            .Select(d=>new ComposedDesignItem(d.GUID,d.Name)).ToListAsync(ct);
        return new(page,rows.Count>50,rows.Take(50).ToArray());
    }

    // Author-scoped saved definition only; not a current authorization or metadata verification.
    public async Task<ComposedDesignOpen> Open(Guid id,CancellationToken ct=default)
    {
        var empty=new Dictionary<string,string?>();
        var r=await Resolve(id,new CompositionRuntimeValues(empty,empty),ct);
        return new(r.Design.Guid,r.Design.Name,r.Design.Definition);
    }

    private async Task<(ComposedReportDesignDto Design,CompositionPreviewRequest Request)> Resolve(Guid id,CompositionRuntimeValues values,CancellationToken ct)
    {
        var scope=await Scope();
        if(id==Guid.Empty)throw Denied();
        var entity=await db.ComposedReportDesign.AsNoTracking().SingleOrDefaultAsync(d=>d.GUID==id&&
            d.OwnerRoleGuid==scope.Role&&d.OrganizationGuid==scope.Org,ct)??throw Denied();
        try
        {
            var definition=JsonSerializer.Deserialize<CompositionDefinition>(entity.DefinitionJson,Json)??throw Denied();
            var columns=JsonSerializer.Deserialize<CustomQueryVerifiedColumn[]>(entity.SchemaJson,Json)??throw Denied();
            var request=Bind(definition,values);
            if(request.Left.TableGuid!=entity.LeftTableGuid||request.Right.TableGuid!=entity.RightTableGuid||
                request.Left.RevisionGuid!=entity.LeftRevisionGuid||request.Right.RevisionGuid!=entity.RightRevisionGuid||
                !ValidSchema(columns,request.Projection.Count))throw Denied();
            return (new(entity.GUID,entity.Name,Freeze(request),columns),request);
        }
        catch(JsonException){throw Denied();}
    }

    public async Task<ComposedReportDesignDto> Read(Guid id,CompositionRuntimeValues values,CancellationToken ct=default)
    {
        var r=await Resolve(id,values,ct);
        var verified=await composition.Verify(r.Request,ct);
        if(!r.Design.Columns.SequenceEqual(verified))throw Denied();
        return r.Design;
    }

    public async Task<ComposedReportDesignPreview> Preview(Guid id,CompositionRuntimeValues values,CancellationToken ct=default)
    {
        var r=await Resolve(id,values,ct);
        var result=await composition.Preview(r.Request,ct,r.Design.Columns);
        if(!r.Design.Columns.SequenceEqual(result.Columns))throw Denied();
        return new(r.Design,result.Rows,result.HasMore);
    }
    // Internal source for future footer orchestration. Never exposed as an unbounded preview.
    public async Task<ComposedReportDesignCompleteData> ReadComplete(Guid id,CompositionRuntimeValues values,CancellationToken ct=default)
    {
        if(!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var token=budget.Token;
            token.ThrowIfCancellationRequested();
            var scope=await Scope();
            var r=await Resolve(id,values,token);
            var result=await composition.ReadComplete(r.Request,r.Design.Columns,token);
            if(!r.Design.Columns.SequenceEqual(result.Columns))throw Denied();
            // Re-bind the frozen runtime dictionaries, not caller-owned mutable dictionaries.
            var refreshed=await Resolve(id,new CompositionRuntimeValues(r.Request.Left.Values,r.Request.Right.Values),token);
            if(!refreshed.Design.Columns.SequenceEqual(r.Design.Columns)||
                JsonSerializer.Serialize(refreshed.Design.Definition,Json)!=JsonSerializer.Serialize(r.Design.Definition,Json)||
                await Scope()!=scope||!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))throw Denied();
            token.ThrowIfCancellationRequested();
            return new(r.Design,Array.AsReadOnly(result.Rows.Select(row=>(IReadOnlyList<string?>)Array.AsReadOnly(row.ToArray())).ToArray()));
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    // No HTTP endpoint. Provisional rows must remain in a private discardable sink.
    public async Task<long> StreamRows(Guid id,CompositionRuntimeValues values,
        Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct=default)
    {
        if(!configuration.GetValue<bool>("Report:EnableIndependentStreaming")||sink==null)throw Denied();
        var scope=await Scope();
        var r=await Resolve(id,values,ct);
        var count=await composition.StreamRows(r.Request,r.Design.Columns,sink,ct);
        var refreshed=await Resolve(id,new CompositionRuntimeValues(r.Request.Left.Values,r.Request.Right.Values),ct);
        if(!refreshed.Design.Columns.SequenceEqual(r.Design.Columns)||
            JsonSerializer.Serialize(refreshed.Design.Definition,Json)!=JsonSerializer.Serialize(r.Design.Definition,Json)||
            await Scope()!=scope||!configuration.GetValue<bool>("Report:EnableIndependentStreaming"))throw Denied();
        ct.ThrowIfCancellationRequested();
        return count;
    }

}
