using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Application.Core.TableRelation_core.Queries;

namespace Application.Repository.Services;

public class TableRelationService(IApplicationDbContext context,IMapper mapper,SqlSourceMetadata metadata):BaseRepository<TableRelation>(context,mapper)
{
    public async Task<List<TableRelationGetRelationsDTO>> GetNewReportTables(Guid reportId,Guid targetId,CancellationToken ct=default)
    {
        var report=await db.Report.AsNoTracking().SingleOrDefaultAsync(r=>r.GUID==reportId,ct)
            ??throw new ServiceExeption("گزارش یافت نشد.");
        var tables=await db.Table.AsNoTracking().ToDictionaryAsync(t=>t.GUID,ct);
        if(!tables.TryGetValue(report.TargetTableGUID,out var root)||!tables.ContainsKey(targetId))
            throw new ServiceExeption("منبع مبنا یا مقصد فعال نیست.");
        var existing=await db.ReportTable.AsNoTracking().Where(r=>r.ReportGUID==reportId).ToListAsync(ct);
        var anchors=new List<RelationAnchor>{new(Guid.Empty,root.GUID,root.EnName,1)};
        anchors.AddRange(existing.Where(r=>r.ParentTableGUID.HasValue&&tables.ContainsKey(r.ParentTableGUID.Value))
            .Select(r=>new RelationAnchor(r.GUID,r.ParentTableGUID!.Value,r.ParentTableAlias,r.Level)));
        var relations=await Table.AsNoTracking().ToListAsync(ct);
        var edges=relations.Where(r=>tables.ContainsKey(r.SrcTableGUID)&&tables.ContainsKey(r.DestTableGUID)
            &&!string.IsNullOrWhiteSpace(r.SrcKey)&&!string.IsNullOrWhiteSpace(r.DestKey))
            .Select(r=>new RelationEdge(r.GUID,r.SrcTableGUID,r.DestTableGUID,r.SrcKey,r.DestKey,r.JoinConditionsJson)).ToList();
        var paths=RelationGraph.Find(anchors,edges,targetId,(a,s)=>existing.Any(r=>r.ChildTableGUID==a.TableGuid
            &&(r.ChildTableAlias==a.Alias||(a.Guid==Guid.Empty&&string.IsNullOrWhiteSpace(r.ChildTableAlias)))
            &&r.ParentTableGUID==s.To&&r.TableRelationGUID==s.RelationGuid
            &&r.ChildColumnName==s.FromKey&&r.ParentColumnName==s.ToKey));
        var keyIds=paths.SelectMany(p=>p.Steps.SelectMany(s=>new[]{s.From,s.To})).Concat(existing.SelectMany(j=>new[]{j.ChildTableGUID??Guid.Empty,j.ParentTableGUID??Guid.Empty})).Append(root.GUID);
        var keys=await ReportSourceLabels.Keys(db,keyIds,ct);
        var result=new List<TableRelationGetRelationsDTO>();
        foreach(var path in paths)
        {
            var used=new HashSet<string>(anchors.Select(a=>a.Alias),StringComparer.OrdinalIgnoreCase);
            var child=path.Anchor;var joins=new List<ReportTable>();var labels=new List<string>();
            foreach(var step in path.Steps)
            {
                var name=tables[step.To].EnName;
                if(name.Length>110)name=name[..110];
                var alias=name;int n=1;while(!used.Add(alias))alias=name+"_"+n++;
                var join=new ReportTable{ReportGUID=reportId,TableRelationGUID=step.RelationGuid,
                    ChildTableGUID=step.From,ParentTableGUID=step.To,ChildTableAlias=child.Alias,ParentTableAlias=alias,
                    ChildColumnName=step.FromKey,ParentColumnName=step.ToKey,Level=child.Level+1,JoinConditionsJson=step.ConditionsJson};
                joins.Add(join);
                var extra=JoinConditionSql.Describe(step.ConditionsJson,child.Alias,alias);
                labels.Add($"{child.Alias}.{step.FromKey} = {alias}.{step.ToKey}"+(extra.Length==0?"":" AND "+extra));
                child=new RelationAnchor(join.GUID,step.To,alias,join.Level);
            }
            result.Add(new TableRelationGetRelationsDTO{Hash=path.Hash(reportId),Start=path.Anchor.Guid,Level=joins.Count,
                Path=string.Join(" → ",labels),DisplayPath=ReportSourceLabels.Build(root,existing.Concat(joins),tables,keys).GetValueOrDefault(joins.Last().GUID)?.Path,ReportTables=joins});
        }
        return result;
    }

    public async Task ValidateKeys(Guid src,Guid dest,string srcKey,string destKey,CancellationToken ct,Guid? current=null,string? conditionsJson=null,bool validateDuplicate=true)
    {
        if(src==Guid.Empty||dest==Guid.Empty||string.IsNullOrWhiteSpace(srcKey)||string.IsNullOrWhiteSpace(destKey))
            throw new ServiceExeption("منبع و ستون هر دو طرف رابطه الزامی است.");
        if(src==dest&&srcKey.Equals(destKey,StringComparison.OrdinalIgnoreCase))
            throw new ServiceExeption("رابطه یک ستون با خودش معتبر نیست.");
        var ids=new[]{src,dest};
        var tables=await db.Table.AsNoTracking().Where(t=>ids.Contains(t.GUID)).Include(t=>t.SqlDatabase).ToDictionaryAsync(t=>t.GUID,ct);
        if(!tables.ContainsKey(src)||!tables.ContainsKey(dest))throw new ServiceExeption("منابع رابطه فعال نیستند.");
        static SourceReference Ref(Table t)=>new(t.SqlDatabase.EnName,t.Schema,t.EnName);
        var a=Ref(tables[src]);var b=Ref(tables[dest]);
        var physical=await metadata.ReadAsync(new[]{a,b},ct);
        var left=physical[a].Columns.FirstOrDefault(c=>c.ColumnName==srcKey);
        var right=physical[b].Columns.FirstOrDefault(c=>c.ColumnName==destKey);
        if(left==null||right==null)throw new ServiceExeption("ستون ارتباط در منبع SQL وجود ندارد.");
        var numeric=new HashSet<int>{48,52,56,59,60,62,106,108,122,127};
        var text=new HashSet<int>{167,175,231,239};
        var comparable=new HashSet<int>(numeric.Concat(text).Concat(new[]{36,40,41,42,43,58,61,104,165,173}));
        if(!comparable.Contains(left.SystemTypeId)||!comparable.Contains(right.SystemTypeId)||
            (left.SystemTypeId!=right.SystemTypeId&&!(numeric.Contains(left.SystemTypeId)&&numeric.Contains(right.SystemTypeId))&&!(text.Contains(left.SystemTypeId)&&text.Contains(right.SystemTypeId))))
            throw new ServiceExeption("نوع داده ستون‌های رابطه سازگار نیست.");
        JoinConditionSql.Compile(conditionsJson,physical[a],physical[b],"src","dest",new());
        if(validateDuplicate&&await Table.AnyAsync(r=>(!current.HasValue||r.GUID!=current.Value)&&
            ((r.SrcTableGUID==src&&r.DestTableGUID==dest&&r.SrcKey==srcKey&&r.DestKey==destKey)||
             (r.SrcTableGUID==dest&&r.DestTableGUID==src&&r.SrcKey==destKey&&r.DestKey==srcKey)),ct))
            throw new ServiceExeption("این رابطه قبلاً ثبت شده است.");
    }
}
