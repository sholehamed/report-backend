using Application.Common.Exceptions;
using Application.Core.Permission_core;

namespace Application.Core.Report_core.Queries;

public sealed record DesignerItem(Guid Guid,string Name);
public sealed record DesignerNode(Guid Guid,Guid? ParentGuid,string Title,string Path,int Level,bool IsRoot,bool HasFields,
    Guid? ParentFieldGuid,Guid? ChildFieldGuid,string? ParentFieldTitle,string? ChildFieldTitle,int ConditionCount,string? SourceTitle=null);
public sealed record DesignerField(Guid Guid,Guid? ReportTableGuid,string SourceName,string Name,string FieldType,string SourceLabel);
public sealed record DesignerOutput(Guid ReportGuid,string ReportName,string Revision,IReadOnlyList<DesignerField> Fields,
    IReadOnlyList<OutputColumnDefinition> Columns,int HiddenColumnCount,IReadOnlyList<DesignerNode> Nodes);
public sealed record DesignerPath(string Hash,string Title,int Level);
public sealed record DesignerFilterField(Guid Guid,string Label,string Source,string Type);
public sealed record DesignerFilterDesign(string Revision,FilterDocument Document,IReadOnlyList<DesignerFilterField> Fields);
public sealed record DesignerCatalogsQuery():IRequest<IReadOnlyList<DesignerItem>>;
public sealed record DesignerSourcesQuery(Guid CatalogGuid):IRequest<IReadOnlyList<DesignerItem>>;
public sealed record DesignerOutputQuery(Guid ReportGuid):IRequest<DesignerOutput>;
public sealed record SaveDesignerOutputCommand(Guid ReportGuid,string Revision,List<OutputColumnDefinition> Columns):IRequest<DesignerOutput>;
public sealed record DesignerPathsQuery(Guid ReportGuid,Guid TargetGuid):IRequest<IReadOnlyList<DesignerPath>>;
public sealed record DesignerFiltersQuery(Guid ReportGuid):IRequest<DesignerFilterDesign>;
public sealed record SaveDesignerFiltersCommand(Guid ReportGuid,string Revision,FilterDocument Document):IRequest<DesignerFilterDesign>;

public static class SemanticLabels
{
    // Do not fall back to physical names when business metadata is absent.
    public static string Title(string? label,string? physical,string fallback)
        => string.IsNullOrWhiteSpace(label)||string.Equals(label.Trim(),physical?.Trim(),StringComparison.OrdinalIgnoreCase)?fallback:label.Trim();
    public static string Kind(string? sqlType)
    {
        var t=(sqlType??"").Split('(')[0].Trim().ToLowerInvariant();
        return t switch{
            "tinyint" or "smallint" or "int" or "bigint" or "decimal" or "numeric" or "money" or "smallmoney" or "real" or "float"=>"number",
            "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext"=>"text",
            "date" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" or "time"=>"date",
            "bit"=>"boolean","uniqueidentifier"=>"identifier",_=>"other"};
    }
    public static List<DesignerNode> Graph(Table root,IEnumerable<ReportTable> joins,IReadOnlyDictionary<Guid,Table> tables,
        IReadOnlyList<OutputSourceField> visible)
    {
        // A registered field is visible only if the role can use that particular report field.
        var groups=visible.GroupBy(f=>f.ReportTableGuid??Guid.Empty).ToDictionary(g=>g.Key,g=>g.ToList());
        List<OutputSourceField> Fields(Guid id)=>groups.GetValueOrDefault(id)??new();
        var rootFields=Fields(Guid.Empty);
        var rootTitle=rootFields.Count>0?Title(root.Name,root.EnName,"منبع اصلی"):"منبع اصلی";
        var first=new DesignerNode(Guid.Empty,null,rootTitle,rootTitle,1,true,rootFields.Count>0,null,null,null,null,0,rootTitle);
        var nodes=new List<DesignerNode>{first};
        var aliases=new Dictionary<string,DesignerNode>(StringComparer.OrdinalIgnoreCase){{root.EnName,first}};
        foreach(var join in joins.OrderBy(j=>j.Level).ThenBy(j=>j.GUID))
        {
            var parent=!string.IsNullOrWhiteSpace(join.ChildTableAlias)&&aliases.TryGetValue(join.ChildTableAlias,out var a)?a:first;
            var fields=Fields(join.GUID);
            var from=Fields(parent.Guid).FirstOrDefault(f=>string.Equals(f.EnName,join.ChildColumnName,StringComparison.OrdinalIgnoreCase));
            var to=fields.FirstOrDefault(f=>string.Equals(f.EnName,join.ParentColumnName,StringComparison.OrdinalIgnoreCase));
            var fromTitle=from==null?null:Title(from.Name,from.EnName,"");
            var toTitle=to==null?null:Title(to.Name,to.EnName,"");
            var target=join.ParentTableGUID is Guid id&&tables.TryGetValue(id,out var table)?table:null;
            var name=fields.Count>0?Title(target?.Name,target?.EnName,"منبع مرتبط"):"منبع میانی";
            var key=fromTitle;
            if(join.ChildTableGUID is Guid child&&tables.TryGetValue(child,out var childTable)&&
                string.Equals(childTable.KeyName,join.ChildColumnName,StringComparison.OrdinalIgnoreCase)&&
                !string.Equals(target?.KeyName,join.ParentColumnName,StringComparison.OrdinalIgnoreCase))
                key=toTitle;
            var title=fields.Count>0&&!string.IsNullOrWhiteSpace(key)?key!:name;
            // Unique visible names without exposing physical aliases.
            var original=title;int n=2;while(nodes.Any(x=>x.Title==title))title=original+" ("+(n++)+")";
            var node=new DesignerNode(join.GUID,parent.Guid,title,parent.Path+" / "+title,join.Level,false,fields.Count>0,
                from?.Guid,to?.Guid,string.IsNullOrWhiteSpace(fromTitle)?null:fromTitle,string.IsNullOrWhiteSpace(toTitle)?null:toTitle,
                JoinConditionSql.Read(join.JoinConditionsJson).Count,name);
            nodes.Add(node);if(!string.IsNullOrWhiteSpace(join.ParentTableAlias))aliases[join.ParentTableAlias]=node;
        }
        return nodes;
    }
    public static List<TableConfig> PublicColumns(IEnumerable<TableConfig> columns)
        => columns.Select(c=>c with{Name=OutputColumnDocument.Alias(c.OutputGuid),PersianName=string.IsNullOrWhiteSpace(c.PersianName)?"ستون خروجی":c.PersianName}).ToList();
    public static ReportPreviewDto Preview(ReportPreviewDto data)
    {
        var columns=PublicColumns(data.Columns);
        var rows=data.Data.Select(row=>{
            var original=(IDictionary<string,object>)row;
            var result=new Dictionary<string,object?>();
            for(int i=0;i<columns.Count;i++)
                result[columns[i].Name]=original.TryGetValue(data.Columns[i].Name,out var value)?value:null;
            return (object)result;
        }).ToList();
        return data with{Columns=columns,Data=rows};
    }
    public static DesignerOutput Output(OutputColumnsDto output,IReadOnlyList<DesignerNode> nodes)
    {
        var map=nodes.ToDictionary(n=>n.Guid);
        var fields=output.Fields.Select((f,i)=>{
            var node=map.GetValueOrDefault(f.ReportTableGuid??Guid.Empty);
            return new DesignerField(f.Guid,f.ReportTableGuid,node?.Path??"منبع اطلاعاتی",Title(f.Name,f.EnName,"فیلد "+(i+1)),
                Kind(f.FieldType),node?.Title??"منبع اطلاعاتی");
        }).ToList();
        return new(output.ReportGuid,output.ReportName,output.Revision,fields,output.Columns,output.HiddenColumnCount,nodes);
    }
}

public sealed class SemanticDesignerService(IApplicationDbContext db,ReportFieldPolicy policy,OutputColumnsService outputs,
    ReportFilterService filters,TableRelationService relations)
{
    public async Task<IReadOnlyList<DesignerItem>> Catalogs(CancellationToken ct)
    {
        var allowed=policy.AllowedFields(policy.Role);
        var rows=await db.SqlDatabase.AsNoTracking().Where(c=>allowed.Any(f=>f.Table.SqlDatabaseGUID==c.GUID))
            .OrderBy(c=>c.FaName).ThenBy(c=>c.GUID).ToListAsync(ct);
        return rows.Select((r,i)=>new DesignerItem(r.GUID,SemanticLabels.Title(r.FaName,r.EnName,"مجموعه اطلاعات "+(i+1)))).ToList();
    }
    public async Task<IReadOnlyList<DesignerItem>> Sources(Guid catalog,CancellationToken ct)
    {
        var allowed=policy.AllowedFields(policy.Role);
        var rows=await db.Table.AsNoTracking().Where(t=>t.SqlDatabaseGUID==catalog&&allowed.Any(f=>f.TableGUID==t.GUID))
            .OrderBy(t=>t.Name).ThenBy(t=>t.GUID).ToListAsync(ct);
        return rows.Select((t,i)=>new DesignerItem(t.GUID,SemanticLabels.Title(t.Name,t.EnName,"منبع اطلاعاتی "+(i+1)))).ToList();
    }
    private async Task<(Table Root,List<ReportTable> Joins,Dictionary<Guid,Table> Tables)> Structure(Guid reportId,CancellationToken ct)
    {
        var report=await db.Report.AsNoTracking().Include(r=>r.TargetTable).SingleOrDefaultAsync(r=>r.GUID==reportId,ct)
            ??throw new ServiceExeption("گزارش یافت نشد.");
        var joins=await db.ReportTable.AsNoTracking().Where(r=>r.ReportGUID==reportId).ToListAsync(ct);
        var ids=joins.SelectMany(j=>new[]{j.ParentTableGUID,j.ChildTableGUID}).Where(x=>x.HasValue).Select(x=>x!.Value).Append(report.TargetTableGUID).Distinct().ToList();
        var tables=new Dictionary<Guid,Table>();
        foreach(var chunk in ids.Chunk(500))
            foreach(var t in await db.Table.AsNoTracking().Where(t=>chunk.Contains(t.GUID)).ToListAsync(ct))tables[t.GUID]=t;
        return(report.TargetTable,joins,tables);
    }
    private async Task<DesignerOutput> Project(OutputColumnsDto dto,CancellationToken ct)
    {
        var s=await Structure(dto.ReportGuid,ct);
        return SemanticLabels.Output(dto,SemanticLabels.Graph(s.Root,s.Joins,s.Tables,dto.Fields));
    }
    public async Task<DesignerOutput> Output(Guid id,CancellationToken ct)=>await Project(await outputs.Read(id,ct),ct);
    public async Task<DesignerOutput> Save(SaveDesignerOutputCommand cmd,CancellationToken ct)
        =>await Project(await outputs.Save(new SaveOutputColumnsCommand(cmd.ReportGuid,cmd.Revision,cmd.Columns),ct),ct);
    public async Task<IReadOnlyList<DesignerPath>> Paths(Guid reportId,Guid targetId,CancellationToken ct)
    {
        await policy.RequireSource(targetId,ct);
        var s=await Structure(reportId,ct);
        var output=await outputs.Read(reportId,ct);
        var nodes=SemanticLabels.Graph(s.Root,s.Joins,s.Tables,output.Fields).ToDictionary(n=>n.Guid);
        var candidates=await relations.GetNewReportTables(reportId,targetId,ct);
        var ids=candidates.SelectMany(p=>p.ReportTables.SelectMany(j=>new[]{j.ChildTableGUID,j.ParentTableGUID})).Where(x=>x.HasValue).Select(x=>x!.Value).Distinct().ToList();
        var tables=new Dictionary<Guid,Table>();var keys=new List<Field>();
        var allowed=policy.AllowedFields(policy.Role);
        foreach(var chunk in ids.Chunk(500))
        {
            foreach(var t in await db.Table.AsNoTracking().Where(t=>chunk.Contains(t.GUID)).ToListAsync(ct))tables[t.GUID]=t;
            keys.AddRange(await allowed.Where(f=>chunk.Contains(f.TableGUID)).ToListAsync(ct));
        }
        string? Key(Guid? table,string column)
        {
            var f=keys.FirstOrDefault(x=>x.TableGUID==table&&x.EnName==column);
            return f==null?null:SemanticLabels.Title(f.Name,f.EnName,"");
        }
        return candidates.Select((p,i)=>{
            var parts=new List<string>{nodes.GetValueOrDefault(p.Start)?.Path??"منبع اصلی"};
            foreach(var j in p.ReportTables)
            {
                var t=j.ParentTableGUID is Guid id?tables.GetValueOrDefault(id):null;
                var permitted=keys.Any(k=>k.TableGUID==j.ParentTableGUID);
                var name=permitted?SemanticLabels.Title(t?.Name,t?.EnName,"منبع مرتبط"):"منبع میانی";
                var key=Key(j.ChildTableGUID,j.ChildColumnName);
                if(j.ChildTableGUID is Guid c&&tables.TryGetValue(c,out var child)&&child.KeyName==j.ChildColumnName&&t?.KeyName!=j.ParentColumnName)
                    key=Key(j.ParentTableGUID,j.ParentColumnName);
                parts.Add(permitted&&!string.IsNullOrWhiteSpace(key)?key!+" ("+name+")":name);
            }
            return new DesignerPath(p.Hash,string.Join(" / ",parts)+" · مسیر "+(i+1),p.Level);
        }).ToList();
    }
    private async Task<DesignerFilterDesign> FilterProjection(Guid id,FilterDesignDto dto,CancellationToken ct)
    {
        var output=await Output(id,ct);
        var byId=output.Fields.ToDictionary(f=>f.Guid);
        return new(dto.Revision,dto.Document,dto.Fields.Where(f=>byId.ContainsKey(f.Guid)).Select(f=>
            new DesignerFilterField(f.Guid,byId[f.Guid].Name,byId[f.Guid].SourceName,f.Type)).ToList());
    }
    public async Task<DesignerFilterDesign> Filters(Guid id,CancellationToken ct)=>await FilterProjection(id,await filters.Design(id,ct),ct);
    public async Task<DesignerFilterDesign> SaveFilters(SaveDesignerFiltersCommand cmd,CancellationToken ct)
        =>await FilterProjection(cmd.ReportGuid,await filters.Save(new SaveFilterDesignCommand(cmd.ReportGuid,cmd.Revision,cmd.Document),ct),ct);
}
public sealed class DesignerCatalogsHandler(SemanticDesignerService s):IRequestHandler<DesignerCatalogsQuery,IReadOnlyList<DesignerItem>>{public Task<IReadOnlyList<DesignerItem>> Handle(DesignerCatalogsQuery r,CancellationToken ct)=>s.Catalogs(ct);}
public sealed class DesignerSourcesHandler(SemanticDesignerService s):IRequestHandler<DesignerSourcesQuery,IReadOnlyList<DesignerItem>>{public Task<IReadOnlyList<DesignerItem>> Handle(DesignerSourcesQuery r,CancellationToken ct)=>s.Sources(r.CatalogGuid,ct);}
public sealed class DesignerOutputHandler(SemanticDesignerService s):IRequestHandler<DesignerOutputQuery,DesignerOutput>{public Task<DesignerOutput> Handle(DesignerOutputQuery r,CancellationToken ct)=>s.Output(r.ReportGuid,ct);}
public sealed class SaveDesignerOutputHandler(SemanticDesignerService s):IRequestHandler<SaveDesignerOutputCommand,DesignerOutput>{public Task<DesignerOutput> Handle(SaveDesignerOutputCommand r,CancellationToken ct)=>s.Save(r,ct);}
public sealed class DesignerPathsHandler(SemanticDesignerService s):IRequestHandler<DesignerPathsQuery,IReadOnlyList<DesignerPath>>{public Task<IReadOnlyList<DesignerPath>> Handle(DesignerPathsQuery r,CancellationToken ct)=>s.Paths(r.ReportGuid,r.TargetGuid,ct);}
public sealed class DesignerFiltersHandler(SemanticDesignerService s):IRequestHandler<DesignerFiltersQuery,DesignerFilterDesign>{public Task<DesignerFilterDesign> Handle(DesignerFiltersQuery r,CancellationToken ct)=>s.Filters(r.ReportGuid,ct);}
public sealed class SaveDesignerFiltersHandler(SemanticDesignerService s):IRequestHandler<SaveDesignerFiltersCommand,DesignerFilterDesign>{public Task<DesignerFilterDesign> Handle(SaveDesignerFiltersCommand r,CancellationToken ct)=>s.SaveFilters(r,ct);}
