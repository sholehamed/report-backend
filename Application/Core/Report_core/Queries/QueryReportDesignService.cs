using System.Text.Json;
using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record QueryReportDesignDto(Guid Guid,string Name,Guid QueryGuid,Guid RevisionGuid,
    IReadOnlyList<CustomQueryVerifiedColumn> Columns,IReadOnlyList<int> SelectedOrdinals)
{
    public string SourceKind=>"query";
    public bool RuntimeAvailable=>false;
}
public sealed record QueryReportDesignPreview(QueryReportDesignDto Design,IReadOnlyList<IReadOnlyList<string?>> Rows,bool HasMore)
{
    public int PreviewLimit=>100;
}

public sealed record QueryReportDesignCompleteData(QueryReportDesignDto Design,IReadOnlyList<IReadOnlyList<string?>> Rows);

// Deliberately separate from the legacy physical-report compiler.
public sealed class QueryReportDesignService(IApplicationDbContext db,CustomQueryMetadataService metadata,IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("طرح گزارش کوئری در دسترس نیست یا ساختار آن تغییر کرده است.");
    private void RequireEnabled()
    {
        if(!configuration.GetValue<bool>("Report:EnableQueryReportDesigns"))throw Denied();
    }

    // List is metadata-only; reading or previewing a design revalidates the live schema.
    public async Task<QueryReportDesignPage> List(Guid queryGuid,Guid revisionGuid,int page,CustomQueryDraftStore store,CancellationToken ct=default)
    {
        RequireEnabled();
        if(queryGuid==Guid.Empty||revisionGuid==Guid.Empty||page<1||page>100000)throw Denied();
        _=await store.Read(queryGuid,revisionGuid,ct);
        var items=await db.QueryReportDesign.AsNoTracking().Where(d=>d.RevisionGuid==revisionGuid)
            .OrderBy(d=>d.GUID).Skip((page-1)*50).Take(51)
            .Select(d=>new QueryReportDesignItem(d.GUID,d.Name)).ToListAsync(ct);
        return new(page,items.Count>50,items.Take(50).ToArray());
    }

    private static bool ValidSelection(IReadOnlyList<int>? selected,IReadOnlyList<CustomQueryVerifiedColumn> columns)
        =>selected!=null&&selected.Count is >=1 and <=64&&selected.Distinct().Count()==selected.Count&&
            selected.All(n=>columns.Any(c=>c.Ordinal==n));
    private static (CustomQueryVerifiedColumn[] Columns,int[] Selected) Decode(QueryReportDesign entity)
    {
        try
        {
            var columns=JsonSerializer.Deserialize<CustomQueryVerifiedColumn[]>(entity.SchemaJson,Json);
            var selected=JsonSerializer.Deserialize<int[]>(entity.SelectedOrdinalsJson,Json);
            if(columns==null||columns.Length is <1 or >64||
                columns.Where((c,i)=>c==null||c.Ordinal!=i+1).Any()||!ValidSelection(selected,columns))throw Denied();
            return (columns,selected!);
        }
        catch(JsonException){throw Denied();}
    }
    private static QueryReportDesignDto Describe(QueryReportDesign entity,Guid queryGuid,CustomQueryVerifiedColumn[] columns,int[] selected)
        =>new(entity.GUID,entity.Name,queryGuid,entity.RevisionGuid,columns,selected);

    public async Task<QueryReportDesignDto> Create(string name,Guid queryGuid,Guid revisionGuid,
        IReadOnlyList<int> selectedOrdinals,IReadOnlyDictionary<string,string?> values,CancellationToken ct=default)
    {
        RequireEnabled();
        if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>256||selectedOrdinals==null||
            selectedOrdinals.Count is <1 or >64||values==null)throw Denied();
        var verified=await metadata.Verify(queryGuid,revisionGuid,values,ct);
        var columns=verified.Columns.ToArray();var selected=selectedOrdinals.ToArray();
        if(columns.Length>64||!ValidSelection(selected,columns))throw Denied();
        var entity=new QueryReportDesign{Name=name.Trim(),RevisionGuid=verified.RevisionGuid,
            SchemaJson=JsonSerializer.Serialize(columns,Json),SelectedOrdinalsJson=JsonSerializer.Serialize(selected,Json),Created=DateTime.UtcNow};
        db.QueryReportDesign.Add(entity);
        try{await db.SaveChangesAsync(ct);}
        catch(DbUpdateException){throw Denied();}
        return Describe(entity,verified.QueryGuid,columns,selected);
    }

    private async Task<(QueryReportDesign Entity,Guid QueryGuid,CustomQueryVerifiedColumn[] Columns,int[] Selected)> Resolve(Guid id,CancellationToken ct)
    {
        RequireEnabled();
        if(id==Guid.Empty)throw Denied();
        var entity=await db.QueryReportDesign.AsNoTracking().Include(x=>x.Revision).SingleOrDefaultAsync(x=>x.GUID==id,ct);
        if(entity==null||entity.Revision==null)throw Denied();
        var (columns,selected)=Decode(entity);
        return (entity,entity.Revision.QueryGuid,columns,selected);
    }
    private static void RequireSchema(IReadOnlyList<CustomQueryVerifiedColumn> saved,IReadOnlyList<CustomQueryVerifiedColumn> current)
    {
        if(!saved.SequenceEqual(current))throw Denied();
    }
    public async Task<QueryReportDesignDto> Read(Guid id,IReadOnlyDictionary<string,string?> values,CancellationToken ct=default)
    {
        var r=await Resolve(id,ct);
        var verified=await metadata.Verify(r.QueryGuid,r.Entity.RevisionGuid,values,ct);
        RequireSchema(r.Columns,verified.Columns);
        return Describe(r.Entity,r.QueryGuid,r.Columns,r.Selected);
    }
    public async Task<QueryReportDesignPreview> Preview(Guid id,IReadOnlyDictionary<string,string?> values,CancellationToken ct=default)
    {
        var r=await Resolve(id,ct);
        var verified=await metadata.Preview(r.QueryGuid,r.Entity.RevisionGuid,values,ct);
        RequireSchema(r.Columns,verified.Columns);
        var rows=verified.Rows.Select(row=>(IReadOnlyList<string?>)r.Selected.Select(n=>row[n-1]).ToArray()).ToArray();
        return new(Describe(r.Entity,r.QueryGuid,r.Columns,r.Selected),rows,verified.HasMore);
    }
    // Internal source for future footer orchestration. Not exposed as a preview or download endpoint.
    public async Task<QueryReportDesignCompleteData> ReadComplete(Guid id,IReadOnlyDictionary<string,string?> values,CancellationToken ct=default)
    {
        if(!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var token=budget.Token;
            var r=await Resolve(id,token);
            var complete=await metadata.ReadComplete(r.QueryGuid,r.Entity.RevisionGuid,values,r.Columns,token);
            RequireSchema(r.Columns,complete.Columns);
            var refreshed=await Resolve(id,token);
            if(refreshed.QueryGuid!=r.QueryGuid||refreshed.Entity.RevisionGuid!=r.Entity.RevisionGuid||
                !refreshed.Columns.SequenceEqual(r.Columns)||!refreshed.Selected.SequenceEqual(r.Selected)||
                !configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))throw Denied();
            token.ThrowIfCancellationRequested();
            var rows=complete.Rows.Select(row=>(IReadOnlyList<string?>)Array.AsReadOnly(r.Selected.Select(n=>row[n-1]).ToArray())).ToArray();
            return new(Describe(r.Entity,r.QueryGuid,r.Columns,r.Selected),Array.AsReadOnly(rows));
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    // Private export sink. No HTTP endpoint; the caller must discard its
    // incomplete spool on any error, including the final design recheck.
    public async Task<long> StreamRows(Guid id,IReadOnlyDictionary<string,string?> values,
        Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct=default)
    {
        RequireEnabled();
        if(!configuration.GetValue<bool>("Report:EnableIndependentStreaming")||sink==null||values==null)throw Denied();
        var r=await Resolve(id,ct);
        var frozenValues=new Dictionary<string,string?>(values,StringComparer.Ordinal);
        var count=await metadata.StreamRows(r.QueryGuid,r.Entity.RevisionGuid,frozenValues,r.Columns,
            (row,token)=>sink(Array.AsReadOnly(r.Selected.Select(n=>row[n-1]).ToArray()),token),ct);
        var refreshed=await Resolve(id,ct);
        if(refreshed.QueryGuid!=r.QueryGuid||refreshed.Entity.RevisionGuid!=r.Entity.RevisionGuid||
            !refreshed.Columns.SequenceEqual(r.Columns)||!refreshed.Selected.SequenceEqual(r.Selected)||
            !configuration.GetValue<bool>("Report:EnableIndependentStreaming"))throw Denied();
        ct.ThrowIfCancellationRequested();
        return count;
    }

}
