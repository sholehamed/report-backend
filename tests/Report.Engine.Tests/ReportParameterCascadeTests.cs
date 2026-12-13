using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportParameterCascadeTests
{
    private static ReportParameterDefinition Node(string key,bool table=true,string type="integer")
    {
        var binding=new ReportParameterBinding(Guid.NewGuid(),"sql",Guid.NewGuid(),"@"+key);
        return new(Guid.NewGuid(),key,type,"single",true,new(key,table?"select":"number",0),
            table?"table":"free",Array.Empty<ReportParameterOption>(),null,new[]{binding},
            table?new ReportParameterTableSource(Guid.NewGuid(),Guid.NewGuid(),type):null);
    }
    private static ReportParameterDependency Edge(ReportParameterDefinition parent)=>new(parent.Id,Guid.NewGuid());

    [Fact]
    public void OrdersArbitraryDepthAndMultipleParentsBeforeChildRegardlessOfPresentation()
    {
        var root=Node("root",false);
        var middle=Node("middle") with{Dependencies=new[]{Edge(root)}};
        var leaf=Node("leaf") with{Dependencies=new[]{Edge(middle),Edge(root)}};
        var tail=Node("tail") with{Dependencies=new[]{Edge(leaf)}};
        var order=ReportParameterCascade.Order(new(1,new[]{tail,leaf,middle,root}));
        Assert.Equal(new[]{root.Id,middle.Id,leaf.Id,tail.Id},order.Select(x=>x.Id));
    }

    [Fact]
    public void OptionContextIncludesOnlyTransitiveAncestorsAndRequestedChild()
    {
        var root=Node("root",false);
        var middle=Node("middle") with{Dependencies=new[]{Edge(root)}};
        var leaf=Node("leaf") with{Dependencies=new[]{Edge(middle),Edge(root)}};
        var unrelated=Node("unrelated",false);
        var sibling=Node("sibling") with{Dependencies=new[]{Edge(root)}};
        var document=new ReportParameterDocument(1,new[]{leaf,unrelated,sibling,middle,root});
        Assert.Equal(new[]{root.Id,middle.Id,leaf.Id},ReportParameterCascade.OptionContext(document,leaf.Id).Select(x=>x.Id));
        Assert.Equal(new[]{root.Id,middle.Id},ReportParameterCascade.OptionContext(document,middle.Id).Select(x=>x.Id));
        Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.OptionContext(document,root.Id));
        Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.OptionContext(document,Guid.NewGuid()));
        Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.OptionContext(document with{
            Parameters=new[]{root,middle,leaf,sibling with{Dependencies=new[]{Edge(sibling)}}}},leaf.Id));
    }

    [Fact]
    public void RejectsSelfIndirectCyclesAndUnknownParents()
    {
        var a=Node("a");var b=Node("b");var c=Node("c");
        Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.Order(new(1,new[]{a with{Dependencies=new[]{Edge(a)}}})));
        Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.Order(new(1,new[]{a with{Dependencies=new[]{Edge(b)}}})));
        Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.Order(new(1,new[]{
            a with{Dependencies=new[]{Edge(b)}},b with{Dependencies=new[]{Edge(c)}},c with{Dependencies=new[]{Edge(a)}}})));
        Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.Order(new(1,new[]{a,a})));
    }

    [Fact]
    public void RejectsUnsupportedParentsChildrenDefaultsAndRepeatedFields()
    {
        var root=Node("root");var other=Node("other");var child=Node("child");var edge=Edge(root);
        void Reject(ReportParameterDefinition candidate,ReportParameterDefinition? parent=null)
            =>Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.Order(new(1,new[]{candidate,parent??root,other})));
        Reject(child with{Dependencies=new[]{edge}},root with{Type="text"});
        Reject(child with{Dependencies=new[]{edge}},root with{Cardinality="multi"});
        Reject(child with{ValueSource="free",TableSource=null,Dependencies=new[]{edge}});
        Reject(child with{Default=new("value",new[]{"1"}),Dependencies=new[]{edge}});
        Reject(child with{Dependencies=new[]{edge,Edge(root)}});
        Reject(child with{Dependencies=new[]{edge,new ReportParameterDependency(other.Id,edge.MatchFieldGuid)}});
        Reject(child with{Dependencies=new[]{edge with{MatchFieldGuid=Guid.Empty}}});
        Reject(child with{Dependencies=new[]{edge with{MatchFieldGuid=child.TableSource!.FieldGuid}}});
        Reject(child with{TableSource=child.TableSource! with{DisplayFieldGuid=edge.MatchFieldGuid},Dependencies=new[]{edge}});
        var many=Enumerable.Range(0,9).Select(i=>Node("p"+i)).ToArray();
        Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.Order(new(1,many.Append(child with{
            Dependencies=many.Select(Edge).ToArray()}).ToArray())));
    }

    [Fact]
    public void PlainBinderCannotAcceptDependentDefinitions()
    {
        var root=Node("root",false);
        var child=Node("child") with{Dependencies=new[]{Edge(root)}};
        var document=new ReportParameterDocument(1,new[]{root,child});
        var targets=document.Parameters.Select(p=>new ReportParameterTarget(p.Bindings[0],p.Type,"single","sql",true,false)).ToArray();
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(document,targets,new[]{
            new ReportParameterInput(root.Id,new("value",new[]{"1"})),
            new ReportParameterInput(child.Id,new("value",new[]{"2"}))},Guid.NewGuid()));
    }
}
