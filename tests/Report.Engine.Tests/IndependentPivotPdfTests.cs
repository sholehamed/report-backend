using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentPivotPdfTests
{
    internal static IndependentSavedPivotPreview Saved(params string?[][] rows)
    {
        var cols=Enumerable.Range(1,4).Select(n=>new CustomQueryVerifiedColumn(n,"محور "+n,231,"nvarchar",40,0,0,true))
            .Append(new CustomQueryVerifiedColumn(5,"عدد",106,"decimal",13,28,8,true)).ToArray();
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),cols);
        var f=cols.Select(TableLayoutField.From).ToArray();
        var count=new ReportPivotMeasure(Guid.NewGuid(),"تعداد","countRows");
        var sum=new ReportPivotMeasure(Guid.NewGuid(),"جمع","sum",f[4]);
        var ratio=new ReportPivotMeasure(Guid.NewGuid(),"نسبت","formula",Formula:new("divide",
            Left:new("measure",MeasureGuid:sum.MeasureGuid),Right:new("measure",MeasureGuid:count.MeasureGuid)));
        var def=new ReportAdvancedPivotDefinition(2,schema.DatasetGuid,new[]{f[0],f[1]},new[]{f[2],f[3]},new[]{count,sum,ratio})
            {RowSubtotals=true,ColumnSubtotals=true};
        return new(Guid.NewGuid(),Guid.NewGuid(),ReportAdvancedPivotContract.Evaluate(schema,def,rows));
    }

    [Fact]
    public void RepeatsRowKeysAndKeepsWholeGroupsAndExactTotalsAcrossBands()
    {
        var saved=Saved(new string?[]{"الف",null,"X","1","10"},
            new[]{"الف","","X","1","20"},new[]{"الف","","X","2","30"},new[]{"ب","1","Y","1","100"});
        var settings=IndependentPrintSettingsContract.Default with{Paper="A5",Orientation="portrait"};
        var doc=IndependentPivotPdf.Build(saved,settings);
        Assert.Equal(settings,doc.PrintSettings);
        Assert.Equal(saved.Result.Columns.Count+1,doc.Datasets.Count);
        foreach(var band in doc.Datasets)
        {
            Assert.True(band.RepeatHeader);
            Assert.Equal(2,band.HeaderRows);
            Assert.Equal(5,band.Columns.Count);
            Assert.Equal(6,band.Headers.Count);
            Assert.Equal(3,band.Headers.Single(c=>c.Row==0&&c.Column==2).ColSpan);
            Assert.Equal(saved.Result.Rows.Count,band.Rows.Count);
            Assert.Equal("[\"الف\",null]",band.Rows[0][1]);
            Assert.Equal("[\"الف\",\"\"]",band.Rows[1][1]);
            Assert.Equal("جمع میانی سطر",band.Rows[2][0]);
            Assert.Equal(4,Assert.Single(band.Footer!.Summaries).RowCount);
        }
        var values=doc.Datasets.SelectMany(b=>Assert.Single(b.Footer!.Summaries).Cells.Skip(2).Select(c=>c.Text)).ToArray();
        Assert.Equal(saved.Result.ColumnTotals.SelectMany(v=>v).Concat(saved.Result.GrandTotals).Select(v=>v??"NULL").ToArray(),values);
        Assert.Equal(new[]{"4","160","40"},values.TakeLast(3).ToArray());
        using var writer=new StringWriter();
        IndependentReportPrintHtml.Write(doc,writer);
        Assert.Equal(doc.Datasets.Count,writer.ToString().Split("<section class=\"band\">",StringSplitOptions.None).Length-1);
        Assert.Contains("colspan=\"3\"",writer.ToString());
    }

    [Fact]
    public void EmptyAndUnsafeTextPreserveSemanticsWithoutMarkupInjection()
    {
        var empty=IndependentPivotPdf.Build(Saved());
        var band=Assert.Single(empty.Datasets);
        Assert.Empty(band.Rows);
        Assert.Equal(new[]{"0","NULL","NULL"},Assert.Single(band.Footer!.Summaries).Cells.Skip(2).Select(c=>c.Text).ToArray());
        var unsafeDoc=IndependentPivotPdf.Build(Saved(new[]{"<script>","&","<img>","1","10"}));
        using var writer=new StringWriter();
        IndependentReportPrintHtml.Write(unsafeDoc,writer);
        var html=writer.ToString();
        Assert.DoesNotContain("<script>",html);
        Assert.DoesNotContain("<img>",html);
        Assert.Contains("&lt;script&gt;",html);
        Assert.Contains("&lt;img&gt;",html);
    }

    [Fact]
    public void RejectsUnprintablyNarrowPaperMalformedMatrixAndCancellation()
    {
        var saved=Saved(new[]{"a","1","X","1","10"});
        var narrow=IndependentPrintSettingsContract.Default with{Paper="custom",CustomWidthMm=50,CustomHeightMm=100,Orientation="portrait"};
        Assert.Throws<ServiceExeption>(()=>IndependentPivotPdf.Build(saved,narrow));
        Assert.Throws<ServiceExeption>(()=>IndependentPivotPdf.Build(saved with{RevisionGuid=Guid.Empty}));
        Assert.Throws<ServiceExeption>(()=>IndependentPivotPdf.Build(saved with{Result=saved.Result with{GrandTotals=new[]{"1"}}}));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>IndependentPivotPdf.Build(saved,null,cancel.Token));
    }
}
