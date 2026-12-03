using Application.Core.TableRelation_core.Queries;
using Xunit;
namespace Report.Engine.Tests;
public class RelationGraphTests
{
    [Fact]
    public void FindsBothDirectionsAndMultiHopWithStableHashes()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();var c=Guid.NewGuid();var report=Guid.NewGuid();
        var ab=new RelationEdge(Guid.NewGuid(),a,b,"DeptId","Id");
        var bc=new RelationEdge(Guid.NewGuid(),c,b,"DeptId","Id");
        var anchors=new[]{new RelationAnchor(Guid.Empty,a,"Staff",1)};
        var path=Assert.Single(RelationGraph.Find(anchors,new[]{ab,bc},c));
        Assert.Equal(2,path.Steps.Count);Assert.Equal("Id",path.Steps[1].FromKey);Assert.Equal("DeptId",path.Steps[1].ToKey);
        Assert.Equal(path.Hash(report),Assert.Single(RelationGraph.Find(anchors,new[]{bc,ab},c)).Hash(report));
        Assert.Empty(RelationGraph.Find(anchors,new[]{ab,bc},c,(_,s)=>s.RelationGuid==ab.Guid));
        Assert.Empty(RelationGraph.Find(anchors,new[]{ab,bc},Guid.NewGuid()));
    }
    [Fact]
    public void ParallelForeignKeysProduceDistinctPathsAndSelfJoinIsSupported()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();var report=Guid.NewGuid();
        var edges=new[]{new RelationEdge(Guid.NewGuid(),a,b,"HomeId","Id"),new RelationEdge(Guid.NewGuid(),a,b,"WorkId","Id")};
        var anchor=new[]{new RelationAnchor(Guid.Empty,a,"Staff",1)};
        var paths=RelationGraph.Find(anchor,edges,b);
        Assert.Equal(2,paths.Count);Assert.Equal(2,paths.Select(p=>p.Hash(report)).Distinct().Count());
        Assert.NotEmpty(RelationGraph.Find(anchor,new[]{new RelationEdge(Guid.NewGuid(),a,a,"ManagerId","Id")},a));
    }
}
