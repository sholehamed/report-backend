using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportAdvancedPivotContractTests
{
    private static (IndependentDatasetSchema Schema,ReportAdvancedPivotDefinition Definition) Setup()
    {
        var fields=Enumerable.Range(1,4).Select(n=>new CustomQueryVerifiedColumn(n,"محور "+n,231,"nvarchar",40,0,0,true))
            .Append(new CustomQueryVerifiedColumn(5,"مقدار",106,"decimal",13,28,8,true)).ToArray();
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),fields);
        var f=fields.Select(TableLayoutField.From).ToArray();
        return (schema,new(2,schema.DatasetGuid,new[]{f[0],f[1]},new[]{f[2],f[3]},new[]{
            new ReportPivotMeasure(Guid.NewGuid(),"تعداد","countRows"),
            new ReportPivotMeasure(Guid.NewGuid(),"جمع","sum",f[4]),
            new ReportPivotMeasure(Guid.NewGuid(),"میانگین","avg",f[4])}));
    }

    [Fact]
    public void CompositeAxesAndMeasuresHaveIndependentRawRowTotals()
    {
        var (schema,def)=Setup();
        var result=ReportAdvancedPivotContract.Evaluate(schema,def,new string?[][]{
            new[]{"B","1","Y","2","100"},new[]{"A","1","X","1","10"},
            new[]{"A","1","X","1","20"},new[]{"A","2","X","2","30"},
            new string?[]{"A","2","X","1",null}});
        Assert.Equal(5,result.SourceRows);
        Assert.Equal(def.Measures.Select(m=>m.MeasureGuid),result.Measures.Select(m=>m.MeasureGuid));
        Assert.Equal(new[]{"X","1"},result.Columns[0]);
        Assert.Equal(new[]{"X","2"},result.Columns[1]);
        Assert.Equal(new[]{"Y","2"},result.Columns[2]);
        Assert.Equal(new[]{"A","1"},result.Rows[0].Key);
        Assert.Equal(new[]{"A","2"},result.Rows[1].Key);
        Assert.Equal(new[]{"B","1"},result.Rows[2].Key);
        Assert.Equal(new[]{"2","30","15"},result.Rows[0].Cells[0]);
        Assert.Equal(new string?[]{"0",null,null},result.Rows[0].Cells[1]);
        Assert.Equal(new string?[]{"1",null,null},result.Rows[1].Cells[0]);
        Assert.Equal(new[]{"2","30","30"},result.Rows[1].Totals);
        Assert.Equal(new[]{"3","30","15"},result.ColumnTotals[0]);
        Assert.Equal(new[]{"5","160","40"},result.GrandTotals);
    }

    [Fact]
    public void CompositeKeysNeverCollapseNullEmptyOrDelimiterValues()
    {
        var (schema,def)=Setup();
        var result=ReportAdvancedPivotContract.Evaluate(schema,def,new string?[][]{
            new string?[]{null,"","X","1","1"},new string?[]{"",null,"X","1","2"},
            new[]{"a|b","c","X","1","3"},new[]{"a","b|c","X","1","4"},
            new[]{"A","b|c","X","1","5"}});
        Assert.Equal(5,result.Rows.Count);
        Assert.Equal(new string?[]{null,""},result.Rows[0].Key);
        Assert.Equal(new string?[]{"",null},result.Rows[1].Key);
        Assert.All(result.Rows,row=>Assert.Equal("1",row.Totals[0]));
        Assert.Equal(new[]{"5","15","3"},result.GrandTotals);
    }

    [Fact]
    public void FreezeDetachesListsAndRejectsDuplicateOrInvalidFieldsAndMeasures()
    {
        var (schema,def)=Setup();
        var fields=def.RowDimensions.ToList();var measures=def.Measures.ToList();
        var frozen=ReportAdvancedPivotContract.Freeze(schema,def with{RowDimensions=fields,Measures=measures});
        fields.Clear();measures.Clear();
        Assert.Equal(2,frozen.RowDimensions.Count);Assert.Equal(3,frozen.Measures.Count);
        foreach(var bad in new[]{
            def with{ContractVersion=1},def with{DatasetGuid=Guid.NewGuid()},
            def with{RowDimensions=Array.Empty<TableLayoutField>()},
            def with{RowDimensions=new[]{def.RowDimensions[0],def.RowDimensions[0]}},
            def with{ColumnDimensions=new[]{def.RowDimensions[0]}},
            def with{ColumnDimensions=new[]{def.ColumnDimensions[0] with{Ordinal=99}}},
            def with{Measures=new[]{def.Measures[0],def.Measures[0]}},
            def with{Measures=new[]{def.Measures[0] with{Operation="sum"}}},
            def with{Measures=new[]{def.Measures[1] with{Value=def.RowDimensions[0]}}},
            def with{Measures=new[]{def.Measures[0] with{Label=" "}}}})
            Assert.Throws<ServiceExeption>(()=>ReportAdvancedPivotContract.Freeze(schema,bad));
    }

    [Fact]
    public void HierarchicalSubtotalsRecomputeEveryIntersectionAndCalculatedMeasure()
    {
        var (schema,def)=Setup();
        var count=def.Measures[0];var average=def.Measures[2];
        var formula=new ReportPivotMeasure(Guid.NewGuid(),"بازسازی مجموع","formula",
            Formula:new("multiply",Left:new("measure",MeasureGuid:count.MeasureGuid),
                Right:new("measure",MeasureGuid:average.MeasureGuid)));
        def=def with{RowSubtotals=true,ColumnSubtotals=true,Measures=def.Measures.Append(formula).ToArray()};
        var data=new[]{
            new[]{"A","1","X","1","10"},new[]{"A","1","X","1","20"},
            new[]{"A","2","X","2","30"},new[]{"B","1","X","1","100"},
            new[]{"B","1","Y","1","40"}};
        var result=ReportAdvancedPivotContract.Evaluate(schema,def,data);
        Assert.Equal(5,result.SourceRows);
        Assert.Equal(5,result.Rows.Count);Assert.Equal(5,result.Columns.Count);
        Assert.Equal(new[]{"A","1"},result.Rows[0].Key);
        Assert.Equal(new[]{"A","2"},result.Rows[1].Key);
        Assert.Equal(new[]{"A"},result.Rows[2].Key);
        Assert.Equal(new[]{"B","1"},result.Rows[3].Key);
        Assert.Equal(new[]{"B"},result.Rows[4].Key);
        Assert.Equal(new[]{"X","1"},result.Columns[0]);
        Assert.Equal(new[]{"X","2"},result.Columns[1]);
        Assert.Equal(new[]{"X"},result.Columns[2]);
        Assert.Equal(new[]{"Y","1"},result.Columns[3]);
        Assert.Equal(new[]{"Y"},result.Columns[4]);
        Assert.Equal(new[]{"3","60","20","60"},result.Rows[2].Cells[2]);
        Assert.Equal(new[]{"3","60","20","60"},result.Rows[2].Totals);
        Assert.Equal(new[]{"4","160","40","160"},result.ColumnTotals[2]);
        Assert.Equal(new[]{"5","200","40","200"},result.GrandTotals);
        Assert.Equal(new string?[]{"0",null,null,null},result.Rows[2].Cells[4]);
        var old=ReportAdvancedPivotContract.Evaluate(schema,def with{RowSubtotals=false,ColumnSubtotals=false},data);
        Assert.Equal(3,old.Rows.Count);Assert.Equal(3,old.Columns.Count);
        Assert.Equal(old.GrandTotals.ToArray(),result.GrandTotals.ToArray());
        var rowOnly=ReportAdvancedPivotContract.Evaluate(schema,def with{ColumnSubtotals=false},data);
        Assert.Equal(5,rowOnly.Rows.Count);Assert.Equal(3,rowOnly.Columns.Count);
        var colOnly=ReportAdvancedPivotContract.Evaluate(schema,def with{RowSubtotals=false},data);
        Assert.Equal(3,colOnly.Rows.Count);Assert.Equal(5,colOnly.Columns.Count);
    }

    [Fact]
    public void PrefixKeysAreDistinctFromNullLeavesAndExpandedMatrixBudgetIsEnforced()
    {
        var (schema,def)=Setup();
        var result=ReportAdvancedPivotContract.Evaluate(schema,def with{RowSubtotals=true},
            new string?[][]{new string?[]{null,null,"X","1","10"},new string?[]{null,"","X","1","20"}});
        Assert.Equal(3,result.Rows.Count);
        Assert.Equal(new string?[]{null,null},result.Rows[0].Key);
        Assert.Equal(new string?[]{null,""},result.Rows[1].Key);
        Assert.Equal(new string?[]{null},result.Rows[2].Key);
        Assert.Equal(new[]{"2","30","15"},result.Rows[2].Totals);
        // 128*32*8 fits the old matrix budget. Distinct proper prefixes
        // double both axes; the expanded matrix must reject instead of truncating.
        var large=def with{Measures=Enumerable.Range(0,8).Select(i=>def.Measures[0] with{MeasureGuid=Guid.NewGuid()}).ToArray()};
        var data=Enumerable.Range(0,128).Select(i=>new[]{i.ToString(),"1",(i%32).ToString(),"1","1"}).ToArray();
        Assert.Equal(128,ReportAdvancedPivotContract.Evaluate(schema,large,data).Rows.Count);
        Assert.Throws<ServiceExeption>(()=>ReportAdvancedPivotContract.Evaluate(schema,
            large with{RowSubtotals=true,ColumnSubtotals=true},data));
    }

    [Fact]
    public void EmptyAndExcessiveMatricesDoNotReturnPartialResults()
    {
        var (schema,def)=Setup();
        var empty=ReportAdvancedPivotContract.Evaluate(schema,def,Array.Empty<string?[]>());
        Assert.Empty(empty.Rows);Assert.Empty(empty.Columns);Assert.Equal(new string?[]{"0",null,null},empty.GrandTotals);
        var large=def with{Measures=Enumerable.Range(0,8).Select(i=>def.Measures[0] with{MeasureGuid=Guid.NewGuid()}).ToArray()};
        var data=Enumerable.Range(0,256).Select(i=>new[]{i.ToString(),"1",(i%64).ToString(),"1","1"}).ToArray();
        Assert.Throws<ServiceExeption>(()=>ReportAdvancedPivotContract.Evaluate(schema,large,data));
        Assert.Throws<ServiceExeption>(()=>ReportAdvancedPivotContract.Evaluate(schema,def,new[]{new[]{"A","1","X","1","bad"}}));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>ReportAdvancedPivotContract.Evaluate(schema,def,data,cancel.Token));
    }
    [Fact]
    public void LegacyWorkbookMergesRowAndColumnPrefixesWithoutJoiningSubtotals()
    {
        var (schema,def)=Setup();
        var result=ReportAdvancedPivotContract.Evaluate(schema,def with{RowSubtotals=true,ColumnSubtotals=true},
            new string?[][]{new[]{"A","1","X","1","10"},new[]{"A","2","X","2","20"},new[]{"B","2","Y","1","30"}});
        var saved=new IndependentSavedPivotPreview(schema.DatasetGuid,Guid.NewGuid(),result);
        using var excel=new System.IO.Compression.ZipArchive(new MemoryStream(IndependentPivotExcel.RenderLegacy(saved)));
        using var stream=excel.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet=System.Xml.Linq.XDocument.Load(stream);
        System.Xml.Linq.XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var merges=sheet.Descendants(ns+"mergeCell").Select(x=>(string?)x.Attribute("ref")).ToArray();
        Assert.Contains("A1:A3",merges); // sticky field header, two dimensions and measure row
        Assert.Contains("A4:A5",merges); // two details under A; A subtotal at row 6 stays separate
        Assert.DoesNotContain("A4:A6",merges);
        Assert.Contains("C1:H1",merges); // X spans both gender leaves, each with three measures
        Assert.Contains("I1:K2",merges); // X subtotal is its own header
        var covered=sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="A5");
        Assert.Empty(covered.Elements());
        Assert.NotEmpty(sheet.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="A6").Elements());
        Assert.Equal("3",(string?)sheet.Descendants(ns+"pane").Single().Attribute("ySplit"));
        var spans=IndependentPivotMatrix.LegacySpans(new IReadOnlyList<string?>[]{new string?[]{null,"1"},new[]{"","1"},new[]{"بدون مقدار","1"}},2);
        Assert.All(spans,s=>Assert.Equal(1,s[0]));
    }

    [Fact]
    public async Task OrdinaryStreamingPivotHandles45000RowsWithoutRelaxingIndependentLimits()
    {
        var (schema,def)=Setup();
        var row=new[]{"A","1","X","1","2"};
        async Task<long> Read(Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken token)
        {
            for(var i=0;i<45_000;i++)await sink(row,token);
            return 45_000;
        }
        var result=await ReportAdvancedPivotContract.EvaluateLegacyStreaming(schema,def,Read);
        Assert.Equal(45_000,result.SourceRows);
        Assert.Equal(new[]{"45000","90000","2"},result.GrandTotals);
        Assert.Single(result.Rows);Assert.Single(result.Columns);
        Assert.Equal(result.GrandTotals,Assert.Single(result.Rows).Totals);
        var saved=new IndependentSavedPivotPreview(schema.DatasetGuid,Guid.NewGuid(),result);
        Assert.Throws<ServiceExeption>(()=>IndependentPivotMatrix.Visit(saved,_=>{}));
        Assert.Throws<ServiceExeption>(()=>IndependentPivotCsv.Render(saved));
        Assert.Throws<ServiceExeption>(()=>IndependentPivotExcel.Render(saved));
        var matrix=new List<string?[]>();
        IndependentPivotMatrix.VisitLegacy(saved,matrix.Add,new[]{"رشته","واحد"},default);
        Assert.Equal(new[]{"رشته","واحد"},matrix[0].Take(2));
        Assert.Equal(new[]{"A","1"},matrix[2].Take(2));
        Assert.Equal("جمع کل",matrix.Last()[0]);
        Assert.DoesNotContain(matrix[0],h=>h!=null&&h.Contains("["));
        Assert.Contains("45000",matrix.Last());
        Assert.Contains("90000",System.Text.Encoding.UTF8.GetString(IndependentPivotCsv.RenderLegacy(saved)));
        using var excel=new System.IO.Compression.ZipArchive(new MemoryStream(IndependentPivotExcel.RenderLegacy(saved)));
        Assert.NotNull(excel.GetEntry("xl/worksheets/sheet1.xml"));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportAdvancedPivotContract.EvaluateStreaming(schema,def,45_000,Read));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportAdvancedPivotContract.EvaluateLegacyStreaming(schema,def,
            async (sink,token)=>{await sink(row,token);return 2;}));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>ReportAdvancedPivotContract.EvaluateLegacyStreaming(schema,def,Read,cancel.Token));
    }

    [Fact]
    public async Task StreamingPivotMatchesExactBufferedMatrixAndRejectsPartialReplay()
    {
        var (schema,def)=Setup();
        def=def with{RowSubtotals=true,ColumnSubtotals=true};
        var rows=new IReadOnlyList<string?>[]{
            new[]{"A","1","X","1","12.34567890"},new[]{"A","2","X","2","-10.00000001"},
            new string?[]{"B","2","Y","2",null}};
        async Task<long> Replay(Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct)
        {
            foreach(var row in rows)await sink(row,ct);
            return rows.Length;
        }
        var expected=ReportAdvancedPivotContract.Evaluate(schema,def,rows);
        var actual=await ReportAdvancedPivotContract.EvaluateStreaming(schema,def,rows.Length,Replay);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(expected),System.Text.Json.JsonSerializer.Serialize(actual));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportAdvancedPivotContract.EvaluateStreaming(schema,def,rows.Length+1,Replay));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportAdvancedPivotContract.EvaluateStreaming(schema,def,rows.Length-1,Replay));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportAdvancedPivotContract.EvaluateStreaming(schema,def,10_001,Replay));
    }

}
