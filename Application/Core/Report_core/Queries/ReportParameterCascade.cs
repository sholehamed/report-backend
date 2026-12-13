using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record ReportParameterDependency(Guid ParentParameterId,Guid MatchFieldGuid);
public sealed record ReportParameterQueryBinding(Guid ParentParameterId,string SqlParameter);

// The definition stores only these semantic edges. Concrete values are resolved at execution.
public sealed record ParameterCascadeCondition(Guid FieldGuid,string Type,string? Value);

public static class ReportParameterCascade
{
    private static ServiceExeption Denied()=>new("وابستگی پارامترهای گزارش معتبر نیست.");
    // Includes the requested child as the last node; unrelated nodes are excluded,
    // but their edges still participate in global cycle/shape validation.
    private static IEnumerable<Guid> Parents(ReportParameterDefinition node)
        =>(node.Dependencies??Array.Empty<ReportParameterDependency>()).Select(e=>e.ParentParameterId)
            .Concat((node.QueryBindings??Array.Empty<ReportParameterQueryBinding>()).Select(e=>e.ParentParameterId)).Distinct();

    public static IReadOnlyList<ReportParameterDefinition> OptionContext(ReportParameterDocument document,Guid childId)
    {
        var ordered=Order(document);
        var child=ordered.SingleOrDefault(p=>p.Id==childId)??throw Denied();
        if(!(child.ValueSource=="table"&&child.Dependencies?.Count>0||child.ValueSource=="query"&&child.QueryBindings?.Count>0)||
            ordered.Count(p=>p.ValueSource is "table" or "query")>16)throw Denied();
        var byId=ordered.ToDictionary(p=>p.Id);
        var included=new HashSet<Guid>();
        void Include(ReportParameterDefinition node)
        {
            if(!included.Add(node.Id))return;
            foreach(var parent in Parents(node))Include(byId[parent]);
        }
        Include(child);
        return ordered.Where(p=>included.Contains(p.Id)).ToArray();
    }

    public static IReadOnlyList<ReportParameterDefinition> Order(ReportParameterDocument document)
    {
        if(document==null||document.ContractVersion!=1||document.Parameters==null||document.Parameters.Count>100)throw Denied();
        var nodes=new Dictionary<Guid,ReportParameterDefinition>();
        foreach(var p in document.Parameters)
            if(p==null||p.Id==Guid.Empty||!nodes.TryAdd(p.Id,p))throw Denied();
        foreach(var p in document.Parameters)
        {
            var queryEdges=p.QueryBindings;
            if(queryEdges?.Count>0)
            {
                if(queryEdges.Count>8||p.ValueSource!="query"||p.QuerySource==null||p.Cardinality!="single"||
                    p.Default?.Mode=="value"||p.Dependencies?.Count>0)throw Denied();
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var edge in queryEdges)
                    if(edge==null||edge.ParentParameterId==p.Id||!nodes.TryGetValue(edge.ParentParameterId,out var parent)||
                        parent.Cardinality!="single"||!ReportParameterScalar.IsSupported(parent.Type)||
                        !CustomQueryDraftAnalyzer.ValidParameterName(edge.SqlParameter)||
                        string.Equals(edge.SqlParameter,"@CurrentOrgLocationGUID",StringComparison.OrdinalIgnoreCase)||
                        !names.Add(edge.SqlParameter))throw Denied();
            }
            var edges=p.Dependencies;
            if(edges==null||edges.Count==0)continue;
            if(edges.Count>8||p.ValueSource!="table"||p.TableSource==null||p.Cardinality!="single"||
                p.Default?.Mode=="value")throw Denied();
            var parents=new HashSet<Guid>();var fields=new HashSet<Guid>();
            foreach(var edge in edges)
            {
                if(edge==null||edge.ParentParameterId==p.Id||!nodes.TryGetValue(edge.ParentParameterId,out var parent)||
                    parent.Cardinality!="single"||!ReportParameterLookupTypes.Supported(parent.Type)||
                    edge.MatchFieldGuid==Guid.Empty||edge.MatchFieldGuid==p.TableSource.FieldGuid||
                    edge.MatchFieldGuid==p.TableSource.DisplayFieldGuid||!parents.Add(edge.ParentParameterId)||
                    !fields.Add(edge.MatchFieldGuid))throw Denied();
            }
        }
        var visiting=new HashSet<Guid>();var visited=new HashSet<Guid>();var ordered=new List<ReportParameterDefinition>();
        void Visit(ReportParameterDefinition node)
        {
            if(visited.Contains(node.Id))return;
            if(!visiting.Add(node.Id))throw Denied();
            foreach(var parent in Parents(node))Visit(nodes[parent]);
            visiting.Remove(node.Id);visited.Add(node.Id);ordered.Add(node);
        }
        foreach(var node in document.Parameters)Visit(node);
        return ordered;
    }
}
