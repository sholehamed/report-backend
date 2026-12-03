using System.Security.Cryptography;
using System.Text;

namespace Application.Core.TableRelation_core.Queries;

public sealed record RelationEdge(Guid Guid,Guid From,Guid To,string FromKey,string ToKey,string? ConditionsJson=null);
public sealed record RelationAnchor(Guid Guid,Guid TableGuid,string Alias,int Level);
public sealed record RelationStep(Guid RelationGuid,Guid From,Guid To,string FromKey,string ToKey,string? ConditionsJson=null);
public sealed record RelationPath(RelationAnchor Anchor,IReadOnlyList<RelationStep> Steps)
{
    public string Hash(Guid reportGuid)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        reportGuid.ToString("N")+"|"+Anchor.Guid.ToString("N")+"|"+string.Join("|",Steps.Select(s=>$"{s.RelationGuid:N}:{s.From:N}:{s.To:N}:{s.FromKey.Length}:{s.FromKey}:{s.ToKey.Length}:{s.ToKey}:{s.ConditionsJson}")))));
}

public static class RelationGraph
{
    public static IReadOnlyList<RelationPath> Find(IReadOnlyList<RelationAnchor> anchors,IReadOnlyList<RelationEdge> edges,Guid target,
        Func<RelationAnchor,RelationStep,bool>? alreadyJoined=null,int maxHops=4,int maxPaths=40)
    {
        var adjacency=edges.SelectMany(e=>new[]{
            new RelationStep(e.Guid,e.From,e.To,e.FromKey,e.ToKey,e.ConditionsJson),
            new RelationStep(e.Guid,e.To,e.From,e.ToKey,e.FromKey,Application.Core.Report_core.Queries.JoinConditionSql.Reverse(e.ConditionsJson))
        }).Distinct().GroupBy(s=>s.From).ToDictionary(g=>g.Key,g=>g.OrderBy(s=>s.RelationGuid).ThenBy(s=>s.FromKey,StringComparer.Ordinal).ToArray());
        var queue=new Queue<(RelationAnchor Anchor,Guid Current,RelationStep[] Steps,HashSet<Guid> Seen)>();
        foreach(var anchor in anchors.OrderBy(a=>a.Level).ThenBy(a=>a.Guid))
            queue.Enqueue((anchor,anchor.TableGuid,Array.Empty<RelationStep>(),new HashSet<Guid>{anchor.TableGuid}));
        var result=new List<RelationPath>();int budget=10000;
        while(queue.Count>0&&result.Count<maxPaths&&budget>0)
        {
            var state=queue.Dequeue();
            if(state.Steps.Length>=maxHops||!adjacency.TryGetValue(state.Current,out var next))continue;
            foreach(var edge in next)
            {
                if(--budget<0)break;
                if(state.Steps.Length==0&&alreadyJoined?.Invoke(state.Anchor,edge)==true)continue;
                // Permit a direct self-join to a new alias, but not arbitrary cycles.
                if(state.Seen.Contains(edge.To)&&!(state.Steps.Length==0&&edge.From==edge.To&&edge.To==target))continue;
                var path=state.Steps.Append(edge).ToArray();
                if(edge.To==target){result.Add(new(state.Anchor,path));if(result.Count>=maxPaths)break;continue;}
                if(path.Length<maxHops){var seen=new HashSet<Guid>(state.Seen){edge.To};queue.Enqueue((state.Anchor,edge.To,path,seen));}
            }
        }
        return result;
    }
}
