using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Microsoft.Data.SqlClient;

namespace Application.Core.Report_core.Queries;

// Versioned public metadata; registered GUIDs are not physical names or report-instance IDs.
public sealed record SemanticSourceField(Guid Guid,string Name,string FieldType,bool Available,bool? Nullable);
public sealed record SemanticSourceDescriptor(int ContractVersion,Guid Guid,string Name,string Kind,
    IReadOnlyList<SemanticSourceField> Fields);
public sealed record SemanticSourceDescriptorQuery(Guid SourceGuid):IRequest<SemanticSourceDescriptor>;

public static class SemanticSourceKinds
{
    public const string Table="table";
    public const string View="view";
    public const string Query="query"; // reserved; never emitted by the physical adapter
    public static string Physical(string type)=>type switch
    {
        "Table"=>Table,
        "View"=>View,
        _=>throw new ServiceExeption("نوع منبع اطلاعاتی پشتیبانی نمی‌شود.")
    };
}

public sealed class SemanticSourceDescriptorHandler(IApplicationDbContext db,ReportFieldPolicy policy,SqlSourceMetadata metadata)
    :IRequestHandler<SemanticSourceDescriptorQuery,SemanticSourceDescriptor>
{
    public async Task<SemanticSourceDescriptor> Handle(SemanticSourceDescriptorQuery request,CancellationToken ct)
    {
        // Check access before inspecting physical metadata; denied and unknown IDs are indistinguishable.
        await policy.RequireSource(request.SourceGuid,ct);
        var allowed=policy.AllowedFields(policy.Role);
        var source=await db.Table.AsNoTracking().Include(t=>t.SqlDatabase)
            .SingleOrDefaultAsync(t=>t.GUID==request.SourceGuid,ct);
        if(source==null||source.SqlDatabase==null)
            throw new ServiceExeption("منبع اطلاعاتی در دسترس نیست.");
        var registered=await allowed.Where(f=>f.TableGUID==request.SourceGuid)
            .OrderBy(f=>f.Name).ThenBy(f=>f.GUID).ToListAsync(ct);
        if(registered.Count==0)throw new ServiceExeption("منبع اطلاعاتی در دسترس نیست.");
        SqlSourceInfo info;
        try
        {
            var reference=new SourceReference(source.SqlDatabase.EnName,source.Schema,source.EnName);
            info=(await metadata.ReadAsync(new[]{reference},ct))[reference];
            _=SqlSourceMetadata.ResolveFilters(info,source);
        }
        catch(ServiceExeption){throw new ServiceExeption("ساختار یا تنظیمات منبع اطلاعاتی معتبر نیست.");}
        catch(SqlException){throw new ServiceExeption("ساختار یا تنظیمات منبع اطلاعاتی معتبر نیست.");}
        var fields=registered.Select((f,i)=>{
            var column=info.Columns.FirstOrDefault(c=>c.ColumnName==f.EnName);
            var kind=column==null?"other":ReportFilterSql.Type(column.SystemTypeId);
            if(kind=="guid")kind="identifier";
            return new SemanticSourceField(f.GUID,SemanticLabels.Title(f.Name,f.EnName,"فیلد "+(i+1)),
                kind,column!=null,column?.IsNullable);
        }).ToList();
        return new(1,source.GUID,SemanticLabels.Title(source.Name,source.EnName,"منبع اطلاعاتی"),
            SemanticSourceKinds.Physical(info.ObjectType),fields);
    }
}
