using System.IO.Compression;
using System.Xml.Linq;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentPivotExcelTests
{
    private static readonly XNamespace Ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static IndependentSavedPivotPreview Saved(params string?[][] rows)
    {
        var cols=Enumerable.Range(1,4).Select(n=>new CustomQueryVerifiedColumn(n,"محور "+n,231,"nvarchar",40,0,0,true))
            .Append(new CustomQueryVerifiedColumn(5,"عدد",106,"decimal",13,28,8,true)).ToArray();
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),cols);
        var f=cols.Select(TableLayoutField.From).ToArray();
        var count=new ReportPivotMeasure(Guid.NewGuid(),"تعداد","countRows");
        var sum=new ReportPivotMeasure(Guid.NewGuid(),"=جمع","sum",f[4]);
        var ratio=new ReportPivotMeasure(Guid.NewGuid(),"نسبت","formula",Formula:new("divide",
            Left:new("measure",MeasureGuid:sum.MeasureGuid),Right:new("measure",MeasureGuid:count.MeasureGuid)));
        var def=new ReportAdvancedPivotDefinition(2,schema.DatasetGuid,new[]{f[0],f[1]},new[]{f[2],f[3]},new[]{count,sum,ratio})
            {RowSubtotals=true,ColumnSubtotals=true};
        return new(Guid.NewGuid(),Guid.NewGuid(),ReportAdvancedPivotContract.Evaluate(schema,def,rows));
    }
    private static Dictionary<string,XDocument> Read(IndependentSavedPivotPreview saved)
    {
        using var buffer=new MemoryStream(IndependentPivotExcel.Render(saved));
        using var zip=new ZipArchive(buffer,ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e=>e.FullName,e=>{using var stream=e.Open();return XDocument.Load(stream);});
    }
    private static XElement Cell(XDocument doc,string address)=>doc.Descendants(Ns+"c").Single(c=>(string?)c.Attribute("r")==address);
    private static string? Value(XElement c)=>c.Element(Ns+"v")?.Value??c.Element(Ns+"is")?.Element(Ns+"t")?.Value;
    private static XElement[] Last(XDocument doc)=>doc.Descendants(Ns+"row").Last().Elements(Ns+"c").ToArray();

    [Fact]
    public void WritesRealGroupedRtlWorkbookAndExactServerTotals()
    {
        var saved=Saved(new string?[]{"الف",null,"X","1","10"},
            new[]{"الف","","X","1","20"},new[]{"الف","","X","2","30"},new[]{"ب","1","Y","1","100"});
        var parts=Read(saved);Assert.Equal(6,parts.Count);
        var sheet=parts["xl/worksheets/sheet1.xml"];
        Assert.Equal("1",(string?)sheet.Descendants(Ns+"sheetView").Single().Attribute("rightToLeft"));
        Assert.Equal("2",(string?)sheet.Descendants(Ns+"pane").Single().Attribute("ySplit"));
        var merges=sheet.Descendants(Ns+"mergeCell").Select(c=>(string?)c.Attribute("ref")).ToArray();
        Assert.Contains("A1:A2",merges);Assert.Contains("B1:B2",merges);
        Assert.Contains("C1:E1",merges);Assert.Contains("I1:K1",merges);
        Assert.Equal(saved.Result.Columns.Count+3,merges.Length);
        Assert.Equal("ستون: [\"X\",\"1\"]",Value(Cell(sheet,"C1")));
        Assert.Equal("جمع میانی ستون: [\"X\"]",Value(Cell(sheet,"I1")));
        Assert.Equal("=جمع",Value(Cell(sheet,"D2")));
        Assert.Equal("inlineStr",(string?)Cell(sheet,"D2").Attribute("t"));
        Assert.Empty(sheet.Descendants(Ns+"f"));
        Assert.Equal("[\"الف\",null]",Value(Cell(sheet,"B3")));
        Assert.Equal("[\"الف\",\"\"]",Value(Cell(sheet,"B4")));
        Assert.Equal("جمع میانی سطر",Value(Cell(sheet,"A5")));
        Assert.Equal(new[]{"4","160","40"},Last(sheet).TakeLast(3).Select(Value).ToArray());
        Assert.All(Last(sheet).TakeLast(3),c=>Assert.NotNull(c.Element(Ns+"v")));
        Assert.Equal("'جدول متقاطع'!$1:$2",parts["xl/workbook.xml"].Descendants(Ns+"definedName").Single().Value);
    }

    [Fact]
    public void PreservesLargeExactNumbersAsTextAndNullAsBlank()
    {
        var saved=Saved(new[]{"=1+1","a,b","@key","1","-12345678901234567890.12345678"});
        var sheet=Read(saved)["xl/worksheets/sheet1.xml"];
        var sum=Last(sheet)[^2];
        Assert.Equal("inlineStr",(string?)sum.Attribute("t"));
        Assert.Equal("-12345678901234567890.12345678",Value(sum));
        Assert.Empty(sheet.Descendants(Ns+"f"));
        var empty=Read(Saved())["xl/worksheets/sheet1.xml"];
        Assert.Equal(3,empty.Descendants(Ns+"row").Count());
        Assert.Equal(new string?[]{"0",null,null},Last(empty).TakeLast(3).Select(Value).ToArray());
    }

    [Fact]
    public void RejectsMalformedAndCancelledMatricesWithoutReturningWorkbook()
    {
        var saved=Saved(new[]{"a","1","X","1","10"});
        Assert.Throws<ServiceExeption>(()=>IndependentPivotExcel.Render(saved with{RevisionGuid=Guid.Empty}));
        Assert.Throws<ServiceExeption>(()=>IndependentPivotExcel.Render(saved with{Result=saved.Result with{GrandTotals=new[]{"1"}}}));
        Assert.Throws<ServiceExeption>(()=>IndependentPivotExcel.Render(saved with{Result=saved.Result with{GrandTotals=new[]{"1","=1+1","10"}}}));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>IndependentPivotExcel.Render(saved,cancel.Token));
    }
}
