using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentDatasetContractTests
{
    private static IndependentDatasetReference Reference(string label="گزارش",string kind="query",Guid? design=null)
        =>new(Guid.NewGuid(),label,kind,design??Guid.NewGuid());
    private static IndependentDatasetManifest Manifest(params IndependentDatasetReference[] datasets)=>new(1,datasets);
    private static CustomQueryDraft Draft(Guid catalog,string name="@id")
        =>new(1,catalog,"گزارش","SELECT Id FROM dbo.Lab WHERE Id = "+name,
            new[]{new CustomQueryParameter(name,"شناسه","integer",true,"user")});
    private static ResolvedIndependentDataset Resolve(IndependentDatasetReference d,Guid catalog,Guid revision,string name="@id")
        =>new(d.DatasetGuid,d.SourceKind,d.DesignGuid,catalog,
            new[]{new ResolvedIndependentSqlInstance(d.DesignGuid,d.DatasetGuid,revision,Draft(catalog,name))});
    private static ReportParameterDefinition Param(string key,string value,params ReportParameterBinding[] bindings)
        =>new(Guid.NewGuid(),key,"integer","single",true,new("عدد","number",0),"free",
            Array.Empty<ReportParameterOption>(),new("value",new[]{value}),bindings);

    [Fact]
    public void FreezesOrderedOccurrencesWithoutRetainingMutableInput()
    {
        var a=Reference("  آمار پروژه‌ها  ");
        var b=Reference("نتایج آزمایش‌ها",design:a.DesignGuid);
        var items=new List<IndependentDatasetReference>{a,b};
        var frozen=IndependentDatasetContract.Freeze(new(1,items));
        items.Clear();
        Assert.Equal(new[]{a.DatasetGuid,b.DatasetGuid},frozen.Datasets.Select(d=>d.DatasetGuid));
        Assert.Equal("آمار پروژه‌ها",frozen.Datasets[0].Label);
        Assert.Equal(a.DesignGuid,frozen.Datasets[1].DesignGuid);
        Assert.Throws<NotSupportedException>(()=>((IList<IndependentDatasetReference>)frozen.Datasets)[0]=b);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void RejectsDatasetCountOutsideBounds(int count)
    {
        var items=Enumerable.Range(0,count).Select(i=>Reference("dataset "+i)).ToArray();
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.Freeze(Manifest(items)));
    }

    [Fact]
    public void AcceptsEightDatasetsAndRejectsBadManifestShapes()
    {
        Assert.Equal(8,IndependentDatasetContract.Freeze(Manifest(
            Enumerable.Range(0,8).Select(i=>Reference("dataset "+i)).ToArray())).Datasets.Count);
        var a=Reference("Alpha");
        foreach(var bad in new[]{
            Manifest(a,a with{Label="Other"}),
            Manifest(a,Reference(" alpha ")),
            Manifest(a with{DatasetGuid=Guid.Empty}),
            Manifest(a with{DesignGuid=Guid.Empty}),
            Manifest(a with{Label=" "}),
            Manifest(a with{Label="a\nb"}),
            Manifest(a with{Label=new string('x',257)}),
            Manifest(a with{SourceKind="table"}),
            Manifest(a with{SourceKind="Query"}),
            Manifest(null!),
            new IndependentDatasetManifest(2,new[]{a}),
            new IndependentDatasetManifest(1,null!)
        })Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.Freeze(bad));
    }

    [Fact]
    public void RepeatedSavedQueryOccurrencesHaveIndependentValuesAndStableTargetIds()
    {
        var a=Reference("اول");var b=Reference("دوم",design:a.DesignGuid);
        var catalog=Guid.NewGuid();var revision=Guid.NewGuid();
        var manifest=Manifest(a,b);
        var resolved=new[]{Resolve(b,catalog,revision),Resolve(a,catalog,revision)};
        var result=IndependentDatasetContract.ResolveTargets(manifest,resolved);
        Assert.Equal(catalog,result.CatalogGuid);
        Assert.Equal(new[]{a.DatasetGuid,b.DatasetGuid},result.Routes.Select(r=>r.TargetInstanceGuid));
        Assert.Equal(result.Routes.ToArray(),IndependentDatasetContract.ResolveTargets(manifest,resolved).Routes.ToArray());
        var targets=result.Targets;
        Assert.All(targets,t=>Assert.Equal(revision,t.Binding.RevisionGuid));
        var p=Param("first","10",targets[0].Binding);
        var q=Param("second","20",targets[1].Binding);
        var bound=ReportParameterContract.Bind(new(1,new[]{p,q}),targets,null,Guid.NewGuid());
        Assert.Equal("10",bound.SqlValues[a.DatasetGuid]["@id"]);
        Assert.Equal("20",bound.SqlValues[b.DatasetGuid]["@id"]);
        Assert.Empty(bound.FilterValues);
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(new(1,new[]{p}),targets,null,Guid.NewGuid()));
    }

    [Fact]
    public void SharedValueCanMapToDifferentNamesAndRevisions()
    {
        var a=Reference("آمار");var b=Reference("نتایج");var catalog=Guid.NewGuid();
        var result=IndependentDatasetContract.ResolveTargets(Manifest(a,b),new[]{
            Resolve(a,catalog,Guid.NewGuid(),"@min"),Resolve(b,catalog,Guid.NewGuid(),"@threshold")});
        var p=Param("shared","5",result.Targets.Select(t=>t.Binding).ToArray());
        var bound=ReportParameterContract.Bind(new(1,new[]{p}),result.Targets,
            new[]{new ReportParameterInput(p.Id,new("value",new[]{"7"}))},Guid.NewGuid());
        Assert.Equal("7",bound.SqlValues[a.DatasetGuid]["@min"]);
        Assert.Equal("7",bound.SqlValues[b.DatasetGuid]["@threshold"]);
        var forged=p with{Bindings=new[]{result.Targets[0].Binding,result.Targets[1].Binding with{RevisionGuid=Guid.NewGuid()}}};
        Assert.Throws<ServiceExeption>(()=>ReportParameterContract.Bind(new(1,new[]{forged}),result.Targets,null,Guid.NewGuid()));
    }

    [Fact]
    public void CompositionOccurrencesKeepInnerAndOuterIdentitiesSeparate()
    {
        var a=Reference("اول","composition");var b=Reference("دوم","composition",a.DesignGuid);
        var catalog=Guid.NewGuid();var inner=Guid.NewGuid();var revision=Guid.NewGuid();
        var targetA=Guid.NewGuid();var targetB=Guid.NewGuid();
        ResolvedIndependentDataset Source(IndependentDatasetReference d,Guid target)
            =>new(d.DatasetGuid,d.SourceKind,d.DesignGuid,catalog,new[]{
                new ResolvedIndependentSqlInstance(inner,target,revision,Draft(catalog))});
        var result=IndependentDatasetContract.ResolveTargets(Manifest(a,b),new[]{Source(a,targetA),Source(b,targetB)});
        Assert.Equal(new[]{new IndependentDatasetTargetRoute(a.DatasetGuid,inner,targetA,revision),
            new IndependentDatasetTargetRoute(b.DatasetGuid,inner,targetB,revision)},result.Routes);
        Assert.Equal(new[]{targetA,targetB},result.Targets.Select(t=>t.Binding.DatasetGuid));
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(a,b),new[]{Source(a,targetA),Source(b,targetA)}));
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(a,b),new[]{Source(a,a.DatasetGuid),Source(b,targetB)}));
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(a,b),new[]{Source(a,b.DatasetGuid),Source(b,targetB)}));
    }

    [Fact]
    public void RejectsMissingMismatchedOrCrossCatalogResolvedSources()
    {
        var a=Reference("اول");var b=Reference("دوم");var catalog=Guid.NewGuid();
        var x=Resolve(a,catalog,Guid.NewGuid());var y=Resolve(b,catalog,Guid.NewGuid());
        var instance=x.SqlInstances[0];
        foreach(var bad in new[]{
            Array.Empty<ResolvedIndependentDataset>(),new[]{x},new[]{x,x},
            new[]{x,y with{DatasetGuid=Guid.NewGuid()}},
            new[]{x,y with{DesignGuid=Guid.NewGuid()}},
            new[]{x,y with{SourceKind="composition"}},
            new[]{x,y with{CatalogGuid=Guid.NewGuid()}},
            new[]{x,y with{CatalogGuid=Guid.Empty}},
            new[]{x with{SqlInstances=Array.Empty<ResolvedIndependentSqlInstance>()},y},
            new[]{x with{SqlInstances=new[]{instance with{TargetInstanceGuid=Guid.NewGuid()}}},y},
            new[]{x with{SqlInstances=new[]{instance with{SourceInstanceGuid=Guid.NewGuid()}}},y},
            new[]{x with{SqlInstances=new[]{instance with{RevisionGuid=Guid.Empty}}},y},
            new[]{x with{SqlInstances=new[]{instance with{Draft=Draft(Guid.NewGuid())}}},y},
            new[]{x with{SqlInstances=new[]{instance with{Draft=instance.Draft with{Sql="DELETE FROM dbo.Lab"}}}},y}
        })Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(a,b),bad));
    }

    [Fact]
    public void RejectsAmbiguousCompositionInnerInstancesAndAllowsParameterlessComposition()
    {
        var a=Reference("ترکیب","composition");var catalog=Guid.NewGuid();
        var one=new ResolvedIndependentSqlInstance(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Draft(catalog));
        var two=one with{SourceInstanceGuid=Guid.NewGuid(),TargetInstanceGuid=Guid.NewGuid()};
        var source=new ResolvedIndependentDataset(a.DatasetGuid,a.SourceKind,a.DesignGuid,catalog,new[]{one,two});
        Assert.Equal(2,IndependentDatasetContract.ResolveTargets(Manifest(a),new[]{source}).Targets.Count);
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(a),new[]{source with{
            SqlInstances=new[]{one,two with{SourceInstanceGuid=one.SourceInstanceGuid}}}}));
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(a),new[]{source with{
            SqlInstances=new[]{one,two,two with{SourceInstanceGuid=Guid.NewGuid(),TargetInstanceGuid=Guid.NewGuid()}}}}));
        var empty=IndependentDatasetContract.ResolveTargets(Manifest(a),new[]{source with{SqlInstances=Array.Empty<ResolvedIndependentSqlInstance>()}});
        Assert.Empty(empty.Targets);Assert.Empty(empty.Routes);
    }

    [Fact]
    public void IdentityRoundTripsAndRevalidatesWithoutPersistingSqlOrRuntimeTargets()
    {
        var a=Reference("اول");var b=Reference("دوم","composition");
        var catalog=Guid.NewGuid();
        var query=Resolve(a,catalog,Guid.NewGuid());
        var left=new ResolvedIndependentSqlInstance(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Draft(catalog,"@left"));
        var right=new ResolvedIndependentSqlInstance(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Draft(catalog,"@right"));
        var composed=new ResolvedIndependentDataset(b.DatasetGuid,b.SourceKind,b.DesignGuid,catalog,new[]{left,right});
        var saved=IndependentDatasetContract.CaptureIdentity(Manifest(a,b),new[]{query,composed});
        var json=System.Text.Json.JsonSerializer.Serialize(saved);
        Assert.DoesNotContain("SELECT",json);
        Assert.DoesNotContain("dbo.Lab",json);
        Assert.DoesNotContain("@left",json);
        Assert.DoesNotContain("Targets",json);
        var reopened=System.Text.Json.JsonSerializer.Deserialize<IndependentDatasetIdentity>(json)!;
        var refreshed=IndependentDatasetContract.RevalidateIdentity(reopened,new[]{
            composed with{SqlInstances=new[]{right,left}},query});
        Assert.Equal(saved.Routes.OrderBy(r=>r.TargetInstanceGuid),refreshed.Routes.OrderBy(r=>r.TargetInstanceGuid));
        Assert.Equal(catalog,refreshed.CatalogGuid);
        var reordered=IndependentDatasetContract.RevalidateIdentity(reopened with{Routes=reopened.Routes.Reverse().ToArray()},
            new[]{query,composed});
        Assert.Equal(saved.Routes.ToArray(),reordered.Routes.ToArray());
        var shared=Param("shared","42",refreshed.Targets.Select(t=>t.Binding).ToArray());
        var bound=ReportParameterContract.Bind(new(1,new[]{shared}),refreshed.Targets,null,Guid.NewGuid());
        Assert.Equal("42",bound.SqlValues[a.DatasetGuid]["@id"]);
        Assert.Equal("42",bound.SqlValues[left.TargetInstanceGuid]["@left"]);
        Assert.Equal("42",bound.SqlValues[right.TargetInstanceGuid]["@right"]);
    }

    [Fact]
    public void CompositionTargetsDistinguishTheTwoSidesWithoutChangingBindingIdentity()
    {
        var a=Reference("ترکیب","composition");var catalog=Guid.NewGuid();var revision=Guid.NewGuid();
        var left=new ResolvedIndependentSqlInstance(Guid.NewGuid(),Guid.NewGuid(),revision,Draft(catalog),"left");
        var right=new ResolvedIndependentSqlInstance(Guid.NewGuid(),Guid.NewGuid(),revision,Draft(catalog),"right");
        var source=new ResolvedIndependentDataset(a.DatasetGuid,a.SourceKind,a.DesignGuid,catalog,new[]{left,right});
        var result=IndependentDatasetContract.ResolveTargets(Manifest(a),new[]{source});
        Assert.Equal(2,result.Targets.Count);
        Assert.Equal("ترکیب · منبع اول",result.Targets[0].SourceLabel);
        Assert.Equal("ترکیب · منبع دوم",result.Targets[1].SourceLabel);
        Assert.Equal(left.TargetInstanceGuid,result.Targets[0].Binding.DatasetGuid);
        Assert.Equal(right.TargetInstanceGuid,result.Targets[1].Binding.DatasetGuid);
        var saved=new IndependentDatasetIdentity(1,Manifest(a),catalog,result.Routes);
        Assert.Equal(result.Targets.ToArray(),IndependentDatasetContract.RevalidateIdentity(saved,new[]{source}).Targets.ToArray());
    }

    [Fact]
    public void RevalidationRejectsMissingDuplicatedSwappedAndStaleRoutes()
    {
        var a=Reference("ترکیب","composition");var catalog=Guid.NewGuid();
        var left=new ResolvedIndependentSqlInstance(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Draft(catalog));
        var right=left with{SourceInstanceGuid=Guid.NewGuid(),TargetInstanceGuid=Guid.NewGuid(),RevisionGuid=Guid.NewGuid()};
        var source=new ResolvedIndependentDataset(a.DatasetGuid,a.SourceKind,a.DesignGuid,catalog,new[]{left,right});
        var saved=IndependentDatasetContract.CaptureIdentity(Manifest(a),new[]{source});
        var l=saved.Routes[0];var r=saved.Routes[1];
        foreach(var bad in new[]{
            saved with{ContractVersion=2},saved with{CatalogGuid=Guid.Empty},saved with{CatalogGuid=Guid.NewGuid()},
            saved with{Routes=Array.Empty<IndependentDatasetTargetRoute>()},saved with{Routes=null!},
            saved with{Routes=new[]{l,l}},saved with{Routes=new[]{l,null!}},
            saved with{Routes=new[]{l with{DatasetGuid=Guid.NewGuid()},r}},
            saved with{Routes=new[]{l with{SourceInstanceGuid=Guid.NewGuid()},r}},
            saved with{Routes=new[]{l with{TargetInstanceGuid=r.TargetInstanceGuid},r with{TargetInstanceGuid=l.TargetInstanceGuid}}},
            saved with{Routes=new[]{l with{RevisionGuid=Guid.NewGuid()},r}},
            saved with{Routes=new[]{l,r,r with{SourceInstanceGuid=Guid.NewGuid()}}}
        })Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.RevalidateIdentity(bad,new[]{source}));
        foreach(var changed in new[]{
            source with{SqlInstances=new[]{left}},
            source with{SqlInstances=new[]{left with{RevisionGuid=Guid.NewGuid()},right}},
            source with{SqlInstances=new[]{left with{TargetInstanceGuid=Guid.NewGuid()},right}},
            source with{SqlInstances=new[]{left with{TargetInstanceGuid=right.TargetInstanceGuid},right with{TargetInstanceGuid=left.TargetInstanceGuid}}},
            source with{SqlInstances=new[]{left with{SourceInstanceGuid=Guid.NewGuid()},right}}
        })Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.RevalidateIdentity(saved,new[]{changed}));
    }

    [Fact]
    public void RepeatedImmutableDesignCannotResolveDifferentPinnedRevisionsOrInnerSources()
    {
        var a=Reference("اول");var b=Reference("دوم",design:a.DesignGuid);
        var catalog=Guid.NewGuid();var x=Resolve(a,catalog,Guid.NewGuid());var y=Resolve(b,catalog,Guid.NewGuid());
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(a,b),new[]{x,y}));
        var c=Reference("ترکیب اول","composition");var d=Reference("ترکیب دوم","composition",c.DesignGuid);
        var inner=new ResolvedIndependentSqlInstance(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Draft(catalog));
        var p=new ResolvedIndependentDataset(c.DatasetGuid,c.SourceKind,c.DesignGuid,catalog,new[]{inner});
        var q=new ResolvedIndependentDataset(d.DatasetGuid,d.SourceKind,d.DesignGuid,catalog,
            new[]{inner with{TargetInstanceGuid=Guid.NewGuid()}});
        Assert.Equal(2,IndependentDatasetContract.ResolveTargets(Manifest(c,d),new[]{p,q}).Routes.Count);
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(c,d),
            new[]{p,q with{SqlInstances=Array.Empty<ResolvedIndependentSqlInstance>()}}));
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(c,d),
            new[]{p,q with{SqlInstances=new[]{q.SqlInstances[0] with{SourceInstanceGuid=Guid.NewGuid()}}}}));
    }

    [Fact]
    public void EnforcesCombinedTargetBudgetAcrossIndependentlyValidSources()
    {
        var catalog=Guid.NewGuid();
        var a=Reference("اول");var b=Reference("دوم");var c=Reference("سوم");
        var names=Enumerable.Range(1,100).Select(i=>"@p"+i).ToArray();
        var many=new CustomQueryDraft(1,catalog,"گزارش",
            "SELECT Id FROM dbo.Lab WHERE "+string.Join(" AND ",names.Select(n=>"Id = "+n)),
            names.Select(n=>new CustomQueryParameter(n,"عدد","integer",true,"user")).ToArray());
        ResolvedIndependentDataset Many(IndependentDatasetReference d)
            =>new(d.DatasetGuid,d.SourceKind,d.DesignGuid,catalog,
                new[]{new ResolvedIndependentSqlInstance(d.DesignGuid,d.DatasetGuid,Guid.NewGuid(),many)});
        var x=Many(a);var y=Many(b);var z=Resolve(c,catalog,Guid.NewGuid());
        Assert.Equal(200,IndependentDatasetContract.ResolveTargets(Manifest(a,b),new[]{x,y}).Targets.Count);
        Assert.Throws<ServiceExeption>(()=>IndependentDatasetContract.ResolveTargets(Manifest(a,b,c),new[]{x,y,z}));
    }
}
