namespace Application.Core.Report_core.Queries;

public sealed record SourceInstanceLabel(Guid Guid,string Label,string Path,string Alias);
public sealed record SourceKeyLabel(Guid TableGuid,string Column,string Label);

public static class ReportSourceLabels
{
    public static async Task<List<SourceKeyLabel>> Keys(IApplicationDbContext db,IEnumerable<Guid> tableIds,CancellationToken ct)
    {
        var result=new List<SourceKeyLabel>();
        foreach(var ids in tableIds.Distinct().Chunk(500))
        {
            var rows=await db.Field.AsNoTracking().Where(f=>ids.Contains(f.TableGUID)&&!f.IsDelete)
                .Select(f=>new {f.TableGUID,f.EnName,f.Name}).ToListAsync(ct);
            result.AddRange(rows.Select(f=>new SourceKeyLabel(f.TableGUID,f.EnName,f.Name)));
        }
        return result;
    }

    public static async Task<Dictionary<Guid,SourceInstanceLabel>> Read(IApplicationDbContext db,Guid reportId,Guid rootId,CancellationToken ct)
    {
        var joins=await db.ReportTable.AsNoTracking().Where(j=>j.ReportGUID==reportId).ToListAsync(ct);
        var ids=joins.SelectMany(j=>new[]{j.ChildTableGUID,j.ParentTableGUID}).Where(id=>id.HasValue).Select(id=>id!.Value)
            .Append(rootId).Distinct().ToList();
        var tables=new Dictionary<Guid,Table>();
        foreach(var chunk in ids.Chunk(500))
            foreach(var table in await db.Table.AsNoTracking().Where(t=>chunk.Contains(t.GUID)).ToListAsync(ct))tables[table.GUID]=table;
        if(!tables.TryGetValue(rootId,out var root))return new();
        return Build(root,joins,tables,await Keys(db,ids,ct));
    }

    public static Dictionary<Guid,SourceInstanceLabel> Build(Table root,IEnumerable<ReportTable> joins,
        IReadOnlyDictionary<Guid,Table> tables,IEnumerable<SourceKeyLabel> keys)
    {
        var lookup=keys.GroupBy(k=>k.TableGuid).ToDictionary(g=>g.Key,g=>g.OrderBy(k=>k.Column,StringComparer.Ordinal).ThenBy(k=>k.Label,StringComparer.Ordinal).ToList());
        string Key(Guid? table,string column)
        {
            if(table.HasValue&&lookup.TryGetValue(table.Value,out var fields))
            {
                var field=fields.FirstOrDefault(f=>string.Equals(f.Column,column,StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(f.Label));
                if(field!=null)return field.Label;
            }
            return column;
        }
        string TableName(Table t)=>string.IsNullOrWhiteSpace(t.Name)?t.EnName:t.Name;
        var rootLabel=new SourceInstanceLabel(Guid.Empty,TableName(root),TableName(root),root.EnName);
        var result=new Dictionary<Guid,SourceInstanceLabel>{{Guid.Empty,rootLabel}};
        var byAlias=new Dictionary<string,SourceInstanceLabel>(StringComparer.OrdinalIgnoreCase){{root.EnName,rootLabel}};
        foreach(var j in joins.OrderBy(j=>j.Level).ThenBy(j=>j.GUID))
        {
            var alias=j.ParentTableAlias;
            var target=j.ParentTableGUID is Guid dest&&tables.TryGetValue(dest,out var table)?TableName(table):alias;
            // The existing-side key normally names the semantic role (Personnel.GenderGUID).
            // For reverse joins from a known PK, prefer the destination FK label instead.
            var key=Key(j.ChildTableGUID,j.ChildColumnName);
            if(j.ChildTableGUID is Guid childId&&tables.TryGetValue(childId,out var child)&&
                string.Equals(child.KeyName,j.ChildColumnName,StringComparison.OrdinalIgnoreCase)&&
                j.ParentTableGUID is Guid parentId&&tables.TryGetValue(parentId,out var parent)&&
                !string.Equals(parent.KeyName,j.ParentColumnName,StringComparison.OrdinalIgnoreCase))
                key=Key(j.ParentTableGUID,j.ParentColumnName);
            var label=string.IsNullOrWhiteSpace(key)?target:key+" ("+target+")";
            var parentPath=!string.IsNullOrWhiteSpace(j.ChildTableAlias)&&byAlias.TryGetValue(j.ChildTableAlias,out var previous)?previous.Path:rootLabel.Path;
            // Alias disambiguates identical labels or parallel branches. It is display metadata only.
            var item=new SourceInstanceLabel(j.GUID,label,parentPath+" / "+label+" ["+alias+"]",alias);
            result[j.GUID]=item;
            if(!string.IsNullOrWhiteSpace(alias))byAlias[alias]=item;
        }
        return result;
    }
}
