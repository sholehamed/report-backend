using Application.Common.Exceptions;
using Dapper;

namespace Application.Core.Report_core.Queries;

// Server-resolved inputs only. Never deserialize these types directly from an HTTP request.
// Physical metadata and grants must be verified on the same restricted connection before execution.
public abstract record ScopedDatasetInput(Guid InstanceGuid,Table Registered,SqlSourceInfo Physical,IReadOnlyCollection<Field> Allowed);
public sealed record ScopedQueryDataset(Guid InstanceGuid,Table Registered,SqlSourceInfo Physical,IReadOnlyCollection<Field> Allowed,
    CustomQueryDraft Draft,IReadOnlyDictionary<string,string?> Values):ScopedDatasetInput(InstanceGuid,Registered,Physical,Allowed);
public sealed record ScopedTableDataset(Guid InstanceGuid,Table Registered,SqlSourceInfo Physical,IReadOnlyCollection<Field> Allowed,
    IReadOnlyList<Guid> FieldGuids):ScopedDatasetInput(InstanceGuid,Registered,Physical,Allowed);
public sealed record DatasetColumnRef(Guid InstanceGuid,int Ordinal);
public sealed record DatasetJoinKey(DatasetColumnRef Left,DatasetColumnRef Right);
public sealed record ScopedDatasetOutput(int Ordinal,DatasetColumnRef Source,string Label,int SqlType);
public sealed record ScopedDatasetPlan(string Sql,DynamicParameters Parameters,string ParameterDeclarations,IReadOnlyList<ScopedDatasetOutput> Outputs);

// Compose complete, scoped SELECTs. No preview row limit is applied to either input.
public static class ScopedDatasetComposition
{
    private static ServiceExeption Denied()=>new("ترکیب منابع یا ستون‌های رابطه معتبر نیست.");
    private const string OrgDeclaration="@CurrentOrgLocationGUID uniqueidentifier";

    public static ScopedDatasetPlan Compile(ScopedDatasetInput left,ScopedDatasetInput right,string joinKind,
        IReadOnlyList<DatasetJoinKey> keys,IReadOnlyList<DatasetColumnRef> projection,Guid organization)
    {
        if(left==null||right==null||left.Registered==null||right.Registered==null||
            left.InstanceGuid==Guid.Empty||right.InstanceGuid==Guid.Empty||left.InstanceGuid==right.InstanceGuid||
            left.Registered.SqlDatabaseGUID==Guid.Empty||left.Registered.SqlDatabaseGUID!=right.Registered.SqlDatabaseGUID||
            organization==Guid.Empty||joinKind is not ("inner" or "left")||keys==null||keys.Count is <1 or >8||
            projection==null||projection.Count is <1 or >64)throw Denied();

        var a=CompileInput(left,organization,0);
        var b=CompileInput(right,organization,1);
        (ScopedQueryOutput Column,string Sql) Resolve(DatasetColumnRef reference)
        {
            if(reference==null||reference.Ordinal<1)throw Denied();
            var (plan,alias)=reference.InstanceGuid==left.InstanceGuid?(a,"[s0]"):
                reference.InstanceGuid==right.InstanceGuid?(b,"[s1]"):throw Denied();
            var column=plan.Outputs.ElementAtOrDefault(reference.Ordinal-1);
            if(column==null||column.Ordinal!=reference.Ordinal)throw Denied();
            return (column,alias+"."+SqlSourceMetadata.Quote(column.Name));
        }

        var conditions=new List<string>();
        var seenKeys=new HashSet<DatasetJoinKey>();
        foreach(var key in keys)
        {
            if(key==null||key.Left==null||key.Right==null||key.Left.InstanceGuid!=left.InstanceGuid||
                key.Right.InstanceGuid!=right.InstanceGuid||!seenKeys.Add(key))throw Denied();
            var x=Resolve(key.Left);var y=Resolve(key.Right);
            if(!CompatibleKey(x.Column.SqlType,y.Column.SqlType))throw Denied();
            conditions.Add(x.Sql+" = "+y.Sql);
        }
        var seen=new HashSet<DatasetColumnRef>();
        var outputs=new List<ScopedDatasetOutput>();
        var columns=new List<string>();
        foreach(var reference in projection)
        {
            if(reference==null||!seen.Add(reference))throw Denied();
            var field=Resolve(reference);
            var ordinal=outputs.Count+1;
            // Do not fall back to physical names when no semantic label was supplied.
            var source=reference.InstanceGuid==left.InstanceGuid?left:right;
            var label=source is ScopedQueryDataset q
                ?q.Draft.OutputLabels?.SingleOrDefault(l=>l.Ordinal==reference.Ordinal)?.Label
                :field.Column.Label;
            outputs.Add(new(ordinal,reference,string.IsNullOrWhiteSpace(label)?"ستون "+ordinal:label,field.Column.SqlType));
            columns.Add(field.Sql+" AS [c"+ordinal+"]");
        }
        var parameters=new DynamicParameters();
        parameters.AddDynamicParams(a.Parameters);
        parameters.AddDynamicParams(b.Parameters);
        // Both compiler invocations receive the same trusted organization. Other names are disjoint.
        var declarations=new List<string>{OrgDeclaration};
        foreach(var plan in new[]{a,b})
        {
            if(plan.ParameterDeclarations==OrgDeclaration)continue;
            if(!plan.ParameterDeclarations.StartsWith(OrgDeclaration+", ",StringComparison.Ordinal))throw Denied();
            declarations.Add(plan.ParameterDeclarations[(OrgDeclaration.Length+2)..]);
        }
        var sql="SELECT "+string.Join(", ",columns)+" FROM ("+a.Sql+") AS [s0] "+
            (joinKind=="left"?"LEFT JOIN":"INNER JOIN")+" ("+b.Sql+") AS [s1] ON "+
            string.Join(" AND ",conditions.Select(c=>"("+c+")"));
        return new(sql,parameters,string.Join(", ",declarations),outputs);
    }

    private static bool CompatibleKey(int left,int right)
    {
        static bool Integer(int t)=>t is 48 or 52 or 56 or 127;
        return Integer(left)&&Integer(right)||left==right&&left is 36 or 104 or 40;
    }

    private static ScopedQueryPlan CompileInput(ScopedDatasetInput input,Guid organization,int slot)
    {
        if(input.Physical==null||input.Allowed==null||input.Physical.ObjectType!="Table")throw Denied();
        if(input is ScopedQueryDataset query)
            return ScopedCustomQueryCompiler.Compile(query.Draft,query.Registered,query.Physical,query.Allowed,organization,query.Values,slot);
        if(input is not ScopedTableDataset table||table.FieldGuids==null||table.FieldGuids.Count is <1 or >64||
            table.FieldGuids.Distinct().Count()!=table.FieldGuids.Count)throw Denied();

        // Field GUIDs are resolved exclusively against the current grants for this registered table.
        var selections=new List<string>();
        var labels=new List<CustomQueryOutputLabel>();
        var physicalNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var id in table.FieldGuids)
        {
            var fields=table.Allowed.Where(f=>f.GUID==id&&!f.IsDelete&&f.TableGUID==table.Registered.GUID).ToArray();
            if(id==Guid.Empty||fields.Length!=1||!physicalNames.Add(fields[0].EnName))throw Denied();
            var field=fields[0];
            var ordinal=selections.Count+1;
            var alias="field"+ordinal;
            selections.Add(SqlSourceMetadata.Quote(field.EnName)+" AS "+SqlSourceMetadata.Quote(alias));
            var label=string.IsNullOrWhiteSpace(field.Name)||field.Name.Length>256?"ستون "+ordinal:field.Name;
            labels.Add(new(ordinal,alias,label));
        }
        var sql="SELECT "+string.Join(", ",selections)+" FROM "+SqlSourceMetadata.Quote(table.Registered.Schema)+"."+
            SqlSourceMetadata.Quote(table.Registered.EnName);
        var draft=new CustomQueryDraft(1,table.Registered.SqlDatabaseGUID,"منبع اطلاعاتی",sql,Array.Empty<CustomQueryParameter>(),labels);
        return ScopedCustomQueryCompiler.Compile(draft,table.Registered,table.Physical,table.Allowed,organization,
            new Dictionary<string,string?>(),slot);
    }
}
