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
        Reject(child with{Dependencies=new[]{edge}},root with{Type="unsupported"});
        var textParent=Node("textParent",true,"text");
        var textChild=child with{Dependencies=new[]{Edge(textParent)}};
        Assert.Equal(new[]{textParent.Id,textChild.Id},ReportParameterCascade.Order(new(1,new[]{textChild,textParent})).Select(p=>p.Id));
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

    private static ReportParameterDefinition QueryNode(string key)
        =>Node(key,false) with{ValueSource="query",Presentation=new(key,"select",0),
            QuerySource=new(Guid.NewGuid(),Guid.NewGuid(),1,"integer")};

    [Fact]
    public void OrdersMixedTableAndQueryEdgesAndIncludesQueryAncestorsInTableOptionContext()
    {
        var root=Node("root",false);
        var intermediate=QueryNode("middle") with{QueryBindings=new[]{
            new ReportParameterQueryBinding(root.Id,"@min"),new ReportParameterQueryBinding(root.Id,"@max")}};
        var child=Node("child") with{Dependencies=new[]{Edge(intermediate)}};
        var unrelated=Node("unrelated",false);
        var document=new ReportParameterDocument(1,new[]{child,intermediate,root,unrelated});
        Assert.Equal(new[]{root.Id,intermediate.Id,child.Id,unrelated.Id},ReportParameterCascade.Order(document).Select(p=>p.Id));
        Assert.Equal(new[]{root.Id,intermediate.Id,child.Id},ReportParameterCascade.OptionContext(document,child.Id).Select(p=>p.Id));
        Assert.Equal(new[]{root.Id,intermediate.Id},ReportParameterCascade.OptionContext(document,intermediate.Id).Select(p=>p.Id));
    }

    [Fact]
    public void RejectsMixedCyclesAndInvalidQueryBindings()
    {
        var root=Node("root");
        var query=QueryNode("query");
        var edge=new ReportParameterQueryBinding(root.Id,"@min");
        void Reject(ReportParameterDefinition candidate,ReportParameterDefinition? parent=null)
            =>Assert.Throws<ServiceExeption>(()=>ReportParameterCascade.Order(new(1,new[]{candidate,parent??root})));
        Reject(query with{QueryBindings=new[]{edge}},root with{Dependencies=new[]{Edge(query)}});
        Reject(query with{QueryBindings=new[]{edge with{ParentParameterId=query.Id}}});
        Reject(query with{QueryBindings=new[]{edge with{ParentParameterId=Guid.NewGuid()}}});
        Reject(query with{QueryBindings=new[]{edge,edge with{SqlParameter="@MIN"}}});
        Reject(query with{QueryBindings=new[]{edge with{SqlParameter="@CurrentOrgLocationGUID"}}});
        Reject(query with{QueryBindings=new[]{edge with{SqlParameter="min"}}});
        Reject(query with{QueryBindings=new[]{edge}},root with{Cardinality="multi"});
        Reject(query with{QueryBindings=new[]{edge},Default=new("value",new[]{"1"})});
        Reject(query with{QueryBindings=new[]{edge},Dependencies=new[]{Edge(root)}});
        Reject(Node("table") with{QueryBindings=new[]{edge}});
        Reject(query with{QueryBindings=Enumerable.Range(0,9).Select(i=>edge with{SqlParameter="@p"+i}).ToArray()});
    }

    [Fact]
    public void PlainBinderCannotAcceptBoundQueryDefinitions()
    {
        var root=Node("root",false);
        var child=QueryNode("child") with{QueryBindings=new[]{new ReportParameterQueryBinding(root.Id,"@min")}};
        var document=new ReportParameterDocument(1,new[]{child,root});
        var targets=document.Parameters.Select(p=>new ReportParameterTarget(p.Bindings[0],p.Type,"single","sql",true,false)).ToArray();
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(document,targets,new[]{
            new ReportParameterInput(root.Id,new("value",new[]{"1"})),
            new ReportParameterInput(child.Id,new("value",new[]{"2"}))},Guid.NewGuid()));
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
