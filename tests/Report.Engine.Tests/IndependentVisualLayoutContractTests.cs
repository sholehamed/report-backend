using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public sealed class IndependentVisualLayoutContractTests
{
    private static IndependentReportDesignDto Report()
    {
        var source=Guid.NewGuid();var dataset=Guid.NewGuid();var revision=Guid.NewGuid();
        var manifest=new IndependentDatasetManifest(1,new[]{new IndependentDatasetReference(dataset,"نمونه","query",source)});
        var identity=new IndependentDatasetIdentity(1,manifest,Guid.NewGuid(),new[]{new IndependentDatasetTargetRoute(dataset,source,dataset,revision)});
        return new(Guid.NewGuid(),"گزارش",identity,new(1,Array.Empty<ReportParameterDefinition>()),
            new[]{new IndependentDatasetSchema(dataset,new[]{new CustomQueryVerifiedColumn(1,"مقدار",56,"int",4,10,0,true)})});
    }
    private static IndependentVisualBlock Text(string text="عنوان")
        =>new(Guid.NewGuid(),"text",Text:text,TextStyle:"title",Alignment:"center");
    [Fact]
    public void FreezesOrderedFlowWithStableIdsAndLeavesLegacyWireShapeUnchanged()
    {
        var report=Report();
        var original=new[]{Text("  عنوان\r\nدوم  "),
            new IndependentVisualBlock(Guid.NewGuid(),"table",report.Schemas[0].DatasetGuid),
            new IndependentVisualBlock(Guid.NewGuid(),"divider"),
            new IndependentVisualBlock(Guid.NewGuid(),"spacer",HeightMm:12),
            new IndependentVisualBlock(Guid.NewGuid(),"pageBreak"),
            new IndependentVisualBlock(Guid.NewGuid(),"signature",Text:"امضا",TextStyle:"body",Alignment:"end")};
        var legacy=new IndependentLayoutDocument(1,Array.Empty<IndependentTableDesign>());
        Assert.DoesNotContain("VisualLayout",System.Text.Json.JsonSerializer.Serialize(legacy));
        var layout=IndependentReportLayoutContract.Freeze(report,legacy with{VisualLayout=new(1,original)});
        var frozen=layout.VisualLayout!;
        Assert.Equal(original.Select(b=>b.BlockGuid),frozen.Blocks.Select(b=>b.BlockGuid));
        Assert.Equal("عنوان\nدوم",frozen.Blocks[0].Text);
        original[0]=Text("دیگر");
        Assert.Equal("عنوان\nدوم",frozen.Blocks[0].Text);
        Assert.Empty(layout.Tables);
    }

    [Fact]
    public void ValidatesSavedReferencesAndOnlyAllowsAdditiveStackedCharts()
    {
        var report=Report();var dataset=report.Schemas[0].DatasetGuid;var measure=Guid.NewGuid();
        var chart=new IndependentVisualBlock(Guid.NewGuid(),"pivotChart",dataset,MeasureGuid:measure,ChartMode:"stacked");
        var pivot=new IndependentVisualBlock(Guid.NewGuid(),"pivot",dataset);
        var formula=new IndependentVisualBlock(Guid.NewGuid(),"rowExpressions",dataset);
        var visual=IndependentVisualLayoutContract.Freeze(report,new(1,new[]{chart,pivot,formula}));
        var field=TableLayoutField.From(report.Schemas[0].Columns[0]);
        ReportAdvancedPivotDefinition Definition(string operation)=>new(2,dataset,new[]{field},new[]{field},
            new[]{new ReportPivotMeasure(measure,"مقدار",operation,field)});
        var expression=new LayoutExpressionProgram(1,dataset,"row",Array.Empty<LayoutExpressionBinding>(),
            new[]{new LayoutExpressionDefinition(Guid.NewGuid(),"ثابت","number",new("literal",LiteralType:"number",Literal:"1"))});
        var doc=new IndependentLayoutDocument(1,Array.Empty<IndependentTableDesign>()){
            VisualLayout=visual,Pivots=new[]{Definition("sum")},Expressions=new[]{expression}};
        IndependentVisualLayoutContract.RequireSources(doc);
        Assert.Throws<ServiceExeption>(()=>IndependentVisualLayoutContract.RequireSources(doc with{Pivots=null}));
        Assert.Throws<ServiceExeption>(()=>IndependentVisualLayoutContract.RequireSources(doc with{Expressions=null}));
        Assert.Throws<ServiceExeption>(()=>IndependentVisualLayoutContract.RequireSources(doc with{Pivots=new[]{Definition("avg")}}));
        var grouped=visual with{Blocks=new[]{chart with{ChartMode="grouped"},pivot,formula}};
        IndependentVisualLayoutContract.RequireSources(doc with{VisualLayout=grouped,Pivots=new[]{Definition("avg")}});
        Assert.Throws<ServiceExeption>(()=>IndependentVisualLayoutContract.Freeze(report,new(1,new[]{chart with{MeasureGuid=null}})));
        Assert.Throws<ServiceExeption>(()=>IndependentVisualLayoutContract.Freeze(report,new(1,new[]{chart with{ChartMode="custom"}})));
        Assert.Throws<ServiceExeption>(()=>IndependentVisualLayoutContract.Freeze(report,new(1,new[]{pivot with{ChartMode="grouped"}})));
    }

    [Fact]
    public void RejectsUnknownSourceKindShapeIdentityAndResourceLimit()
    {
        var report=Report();
        var text=Text();var table=new IndependentVisualBlock(Guid.NewGuid(),"table",report.Schemas[0].DatasetGuid);
        void Invalid(params IndependentVisualBlock[] blocks)=>Assert.Throws<ServiceExeption>(()=>
            IndependentVisualLayoutContract.Freeze(report,new(1,blocks)));
        Invalid();Invalid(text,text);Invalid(text with{BlockGuid=Guid.Empty});
        Invalid(text with{Kind="html"});Invalid(text with{TextStyle="css"});Invalid(text with{Alignment="absolute"});
        Invalid(text with{Text="   "});Invalid(text with{Text="bad\0"});Invalid(text with{Text=new string('x',2001)});
        Invalid(text with{DatasetGuid=table.DatasetGuid});Invalid(table with{DatasetGuid=Guid.NewGuid()});
        Invalid(table with{Text="SQL"});Invalid(new IndependentVisualBlock(Guid.NewGuid(),"spacer",HeightMm:3));
        Invalid(new IndependentVisualBlock(Guid.NewGuid(),"spacer",HeightMm:121));
        Invalid(new IndependentVisualBlock(Guid.NewGuid(),"pageBreak",HeightMm:10));
        Invalid(new IndependentVisualBlock(Guid.NewGuid(),"signature",Text:"امضا",TextStyle:"title",Alignment:"end"));
        Invalid(Enumerable.Range(0,65).Select(_=>Text()).ToArray());
        Invalid(Enumerable.Range(0,13).Select(_=>Text(new string('x',2000))).ToArray());
        Assert.Throws<ServiceExeption>(()=>IndependentVisualLayoutContract.Freeze(report,new(2,new[]{text})));
    }
}
