using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Domain.Entities;
using Xunit;

namespace Report.Engine.Tests;

public class DesignerRelationTreeTests
{
    [Fact]
    public void ReparentingRelevelsDescendantsAndKeepsSourceInstances()
    {
        var root=Guid.NewGuid();var aTable=Guid.NewGuid();var bTable=Guid.NewGuid();var cTable=Guid.NewGuid();
        var a=new ReportTable{ChildTableGUID=root,ParentTableGUID=aTable,ChildTableAlias="root",ParentTableAlias="a",Level=2};
        var b=new ReportTable{ChildTableGUID=aTable,ParentTableGUID=bTable,ChildTableAlias="a",ParentTableAlias="b",Level=3};
        var c=new ReportTable{ChildTableGUID=bTable,ParentTableGUID=cTable,ChildTableAlias="b",ParentTableAlias="c",Level=4};
        b.ChildTableGUID=root;b.ChildTableAlias="root";
        var id=b.GUID;
        DesignerRelationTree.Relevel("root",root,new[]{c,b,a});
        Assert.Equal(2,b.Level);Assert.Equal(3,c.Level);Assert.Equal(id,b.GUID);
    }
    [Fact]
    public void RejectsCyclesAndSourceAliasMismatches()
    {
        var root=Guid.NewGuid();var aTable=Guid.NewGuid();var bTable=Guid.NewGuid();
        var a=new ReportTable{ChildTableGUID=bTable,ParentTableGUID=aTable,ChildTableAlias="b",ParentTableAlias="a"};
        var b=new ReportTable{ChildTableGUID=aTable,ParentTableGUID=bTable,ChildTableAlias="a",ParentTableAlias="b"};
        Assert.Throws<ServiceExeption>(()=>DesignerRelationTree.Relevel("root",root,new[]{a,b}));
        a.ChildTableAlias="root";
        Assert.Throws<ServiceExeption>(()=>DesignerRelationTree.Relevel("root",root,new[]{a,b}));
        a.ChildTableGUID=root;
        b.ParentTableAlias="a";
        Assert.Throws<ServiceExeption>(()=>DesignerRelationTree.Relevel("root",root,new[]{a,b}));
    }
}
