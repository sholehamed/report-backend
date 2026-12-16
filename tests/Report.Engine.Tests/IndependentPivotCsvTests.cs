using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentPivotCsvTests
{
    private static (IndependentDatasetSchema Schema,ReportAdvancedPivotDefinition Definition) Setup()
    {
        var fields=Enumerable.Range(1,4).Select(n=>new CustomQueryVerifiedColumn(n,"محور "+n,231,"nvarchar",40,0,0,true))
            .Append(new CustomQueryVerifiedColumn(5,"مقدار",106,"decimal",13,28,8,true)).ToArray();
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),fields);
        var f=fields.Select(TableLayoutField.From).ToArray();
        var count=new ReportPivotMeasure(Guid.NewGuid(),"تعداد","countRows");
        var sum=new ReportPivotMeasure(Guid.NewGuid(),"=جمع","sum",f[4]);
        var ratio=new ReportPivotMeasure(Guid.NewGuid(),"نسبت","formula",Formula:new("divide",
            Left:new("measure",MeasureGuid:sum.MeasureGuid),Right:new("measure",MeasureGuid:count.MeasureGuid)));
        return (schema,new(2,schema.DatasetGuid,new[]{f[0],f[1]},new[]{f[2],f[3]},new[]{count,sum,ratio})
            {RowSubtotals=true,ColumnSubtotals=true});
    }

    private static IndependentSavedPivotPreview Saved(params string?[][] rows)
    {
        var (schema,def)=Setup();
        return new(Guid.NewGuid(),Guid.NewGuid(),ReportAdvancedPivotContract.Evaluate(schema,def,rows));
    }

    private static string Read(IndependentSavedPivotPreview saved)
    {
        var bytes=IndependentPivotCsv.Render(saved);
        Assert.Equal(new byte[]{0xef,0xbb,0xbf},bytes.Take(3).ToArray());
        return Encoding.UTF8.GetString(bytes,3,bytes.Length-3);
    }

    [Fact]
    public void ExportsOrderedMatrixWithDistinctKeysAndServerComputedTotals()
    {
        var saved=Saved(new string?[]{"الف",null,"X","1","10"},
            new[]{"الف","","X","1","20"},new[]{"الف","","X","2","30"},
            new[]{"ب","1","Y","1","100"});
        var csv=Read(saved);
        var lines=csv.Split("\r\n",StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(saved.Result.Rows.Count+3,lines.Length);
        Assert.Contains("ستون: [\"\"X\"\",\"\"1\"\"]",lines[0]);
        Assert.Contains("جمع میانی ستون: [\"\"X\"\"]",lines[0]);
        Assert.Contains("\"'=جمع\"",lines[1]);
        Assert.Contains("\"سطر\",\"[\"\"الف\"\",null]\"",csv);
        Assert.Contains("\"سطر\",\"[\"\"الف\"\",\"\"\"\"]\"",csv);
        Assert.Contains("\"جمع میانی سطر\",\"[\"\"الف\"\"]\"",csv);
        Assert.StartsWith("\"جمع کل\",\"\",",lines[^1]);
        Assert.EndsWith("\"4\",\"160\",\"40\"",lines[^1]);
        Assert.EndsWith("\"3\",\"60\",\"20\"",lines.Single(l=>l.StartsWith("\"جمع میانی سطر\",\"[\"\"الف\"\"]\"")));
    }

    [Fact]
    public void PreservesEmptyResultAndNullMeasuresWithoutInventingZero()
    {
        var csv=Read(Saved());
        Assert.Equal("\"نوع سطر\",\"کلید سطر\",\"جمع سطر\",\"جمع سطر\",\"جمع سطر\"\r\n"+
            "\"\",\"\",\"تعداد\",\"'=جمع\",\"نسبت\"\r\n\"جمع کل\",\"\",\"0\",\"\",\"\"\r\n",csv);
    }

    [Fact]
    public void PreservesExactNumericTextAndEscapesUnsafeLabels()
    {
        var saved=Saved(new[]{"=1+1","a,b","@key","1","-12345678901234567890.12345678"});
        var csv=Read(saved);
        Assert.Contains("\"-12345678901234567890.12345678\"",csv);
        Assert.Contains("\"'=جمع\"",csv);
        Assert.Contains("[\"\"=1+1\"\",\"\"a,b\"\"]",csv);
        Assert.Contains("ستون: [\"\"@key\"\",\"\"1\"\"]",csv);
    }

    [Fact]
    public void RejectsMalformedMatrixAndCancellation()
    {
        var saved=Saved(new[]{"a","1","X","1","10"});
        Assert.Throws<ServiceExeption>(()=>IndependentPivotCsv.Render(saved with{RevisionGuid=Guid.Empty}));
        Assert.Throws<ServiceExeption>(()=>IndependentPivotCsv.Render(saved with{Result=saved.Result with{GrandTotals=new[]{"1"}}}));
        Assert.Throws<ServiceExeption>(()=>IndependentPivotCsv.Render(saved with{Result=saved.Result with{GrandTotals=new[]{"1","=1+1","10"}}}));
        Assert.Throws<ServiceExeption>(()=>IndependentPivotCsv.Render(saved with{Result=saved.Result with{Rows=new[]{saved.Result.Rows[0],saved.Result.Rows[0]}}}));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>IndependentPivotCsv.Render(saved,cancel.Token));
    }
}
