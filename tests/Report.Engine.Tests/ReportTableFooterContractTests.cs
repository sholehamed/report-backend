using Microsoft.Extensions.Configuration;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportTableFooterContractTests
{
    private static CustomQueryVerifiedColumn Field(int ordinal,int sqlType=56,byte precision=10,byte scale=0)
        =>new(ordinal,"ستون "+ordinal,sqlType,"test",4,precision,scale,true);
    private static (ReportTableLayout Table,IndependentDatasetSchema Schema) Setup(params CustomQueryVerifiedColumn[] fields)
    {
        if(fields.Length==0)fields=new[]{Field(1),Field(2),Field(3,231,0)};
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),fields);
        var cols=fields.Select(f=>new TableLayoutColumn(Guid.NewGuid(),TableLayoutField.From(f),120,"start")).ToArray();
        return (new(1,Guid.NewGuid(),schema.DatasetGuid,cols,cols.Select(c=>new TableHeaderNode(Guid.NewGuid(),"عنوان",c.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray(),true),schema);
    }
    private static TableFooterCell Aggregate(ReportTableLayout t,string op,int? value=0,int? denominator=null)
        =>new(Guid.NewGuid(),t.Columns[0].ColumnGuid,t.Columns.Count,"aggregate",Operation:op,
            ValueColumnGuid:value.HasValue?t.Columns[value.Value].ColumnGuid:null,
            DenominatorColumnGuid:denominator.HasValue?t.Columns[denominator.Value].ColumnGuid:null);
    private static ReportTableFooter Footer(ReportTableLayout t,params TableFooterCell[] cells)
        =>new(1,t.TableGuid,t.DatasetGuid,"visibleRows",null,cells.Select(c=>new TableFooterRow(new[]{c})).ToArray());
    private static TableFooterSnapshot Snapshot(ReportTableLayout t,params string?[][] rows)
        =>new(t.DatasetGuid,"visibleRows",null,false,rows);
    private static string?[] Evaluate((ReportTableLayout Table,IndependentDatasetSchema Schema) x,ReportTableFooter f,TableFooterSnapshot s)
        =>ReportTableFooterContract.Evaluate(x.Table,x.Schema,f,s).Cells.Select(c=>c.Value).ToArray();

    [Fact]
    public void ComputesWeightedPercentageAndNullAwareAggregates()
    {
        var x=Setup();var t=x.Table;
        var f=Footer(t,Aggregate(t,"sum"),Aggregate(t,"count"),Aggregate(t,"countRows",null),Aggregate(t,"avg"),
            Aggregate(t,"min"),Aggregate(t,"max"),Aggregate(t,"percent",0,1),Aggregate(t,"count",2));
        var s=Snapshot(t,new[]{"10","20",""},new[]{"9","180","text"},new string?[]{null,null,null});
        Assert.Equal(new[]{"19","2","3","9.5","9","10","9.5","2"},Evaluate(x,f,s));
    }

    // Reference PDF p6: project statistics with complete sample counts and
    // out-of-spec counts. The numbers are entirely synthetic.
    [Fact]
    public void ReferenceProjectSummaryUsesWeightedTotalsAndBlankZeroDenominator()
    {
        var x=Setup(Field(1,231,0),Field(2),Field(3));var t=x.Table;
        var project=t.Columns[0].ColumnGuid;var total=t.Columns[1].ColumnGuid;var failed=t.Columns[2].ColumnGuid;
        var f=new ReportTableFooter(1,t.TableGuid,t.DatasetGuid,"dataset",null,new[]{
            new TableFooterRow(new TableFooterCell[]{
                new(Guid.NewGuid(),project,1,"label","جمع کل"),
                new(Guid.NewGuid(),total,1,"aggregate",Operation:"sum",ValueColumnGuid:total),
                new(Guid.NewGuid(),failed,1,"aggregate",Operation:"sum",ValueColumnGuid:failed)}),
            new TableFooterRow(new TableFooterCell[]{
                new(Guid.NewGuid(),project,2,"label","درصد خارج از مشخصات"),
                new(Guid.NewGuid(),failed,1,"aggregate",Operation:"percent",ValueColumnGuid:failed,DenominatorColumnGuid:total)})
        });
        var snapshot=Snapshot(t,new[]{"A","10","5"},new[]{"B","90","5"}) with{Scope="dataset",Complete=true};
        // 10 / 100 = 10%, not the average of the two per-project percentages.
        Assert.Equal(new[]{"جمع کل","100","10","درصد خارج از مشخصات","10"},Evaluate(x,f,snapshot));
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,f,snapshot with{Complete=false}));
        var zero=Snapshot(t,new[]{"A","0","0"}) with{Scope="dataset",Complete=true};
        Assert.Equal(new string?[]{"جمع کل","0","0","درصد خارج از مشخصات",null},Evaluate(x,f,zero));
    }

    [Fact]
    public void EmptyAndAllNullScopesNeverInventNumericTotals()
    {
        var x=Setup();var t=x.Table;
        var f=Footer(t,Aggregate(t,"sum"),Aggregate(t,"avg"),Aggregate(t,"min"),Aggregate(t,"max"),
            Aggregate(t,"percent",0,1),Aggregate(t,"count"),Aggregate(t,"countRows",null));
        Assert.Equal(new string?[]{null,null,null,null,null,"0","0"},Evaluate(x,f,Snapshot(t)));
        Assert.Equal(new string?[]{null,null,null,null,null,"0","1"},Evaluate(x,f,Snapshot(t,new string?[]{null,null,null})));
        var percent=Footer(t,Aggregate(t,"percent",0,1));
        Assert.Null(Assert.Single(Evaluate(x,percent,Snapshot(t,new[]{"5","2","a"},new[]{"8","-2","b"}))));
        Assert.Null(Assert.Single(Evaluate(x,percent,Snapshot(t,new string?[]{"5",null,"a"}))));
    }

    [Fact]
    public void UsesExactUnitsForLargeValuesAndMixedScales()
    {
        var x=Setup(Field(1,127,19),Field(2,106,28,8));var t=x.Table;
        var f=Footer(t,Aggregate(t,"sum"),Aggregate(t,"sum",1),Aggregate(t,"avg",1),Aggregate(t,"percent",1,0));
        Assert.Equal(new[]{"18446744073709551614","199999999999999999999.99999997","100000000000000000000","1084.202172"},
            Evaluate(x,f,Snapshot(t,new[]{"9223372036854775807","99999999999999999999.99999999"},
                new[]{"9223372036854775807","99999999999999999999.99999998"})));
    }

    [Fact]
    public void RoundsRatiosAtSixDecimalsAwayFromZero()
    {
        var x=Setup(Field(1,106,28,8),Field(2,56));var t=x.Table;
        var f=Footer(t,Aggregate(t,"avg"),Aggregate(t,"percent",0,1));
        Assert.Equal(new[]{"0.000001","0.00005"},Evaluate(x,f,Snapshot(t,new[]{"0.00000050","1"})));
        Assert.Equal(new[]{"-0.000001","-0.00005"},Evaluate(x,f,Snapshot(t,new[]{"-0.00000050","1"})));
        Assert.Equal(new[]{"0","0.000049"},Evaluate(x,f,Snapshot(t,new[]{"0.00000049","1"})));
    }

    [Fact]
    public void NeverTreatsPartialPreviewAsCompleteDatasetOrGroup()
    {
        var x=Setup();var t=x.Table;
        var f=Footer(t,Aggregate(t,"sum"));var rows=Snapshot(t,new[]{"10","20","a"});
        var dataset=f with{Scope="dataset"};
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,dataset,rows));
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,dataset,rows with{Scope="dataset"}));
        Assert.Equal("10",Assert.Single(Evaluate(x,dataset,rows with{Scope="dataset",Complete=true})));
        var group=Guid.NewGuid();var grouped=f with{Scope="group",GroupGuid=group};
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,grouped,rows with{Scope="group",GroupGuid=group}));
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,grouped,rows with{Scope="group",GroupGuid=Guid.NewGuid(),Complete=true}));
        Assert.Equal("10",Assert.Single(Evaluate(x,grouped,rows with{Scope="group",GroupGuid=group,Complete=true})));
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,f,rows with{DatasetGuid=Guid.NewGuid()}));
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,f with{GroupGuid=group},rows));
    }

    [Fact]
    public void FreezesFooterAndDerivesContiguousCellGeometry()
    {
        var x=Setup();var t=x.Table;
        var label=new TableFooterCell(Guid.NewGuid(),t.Columns[0].ColumnGuid,2,"label","  جمع کل  ");
        var aggregate=Aggregate(t,"sum") with{StartColumnGuid=t.Columns[2].ColumnGuid,ColSpan=1};
        var cells=new List<TableFooterCell>{label,aggregate};
        var rows=new List<TableFooterRow>{new(cells)};
        var f=new ReportTableFooter(1,t.TableGuid,t.DatasetGuid,"visibleRows",null,rows);
        var result=ReportTableFooterContract.Evaluate(t,x.Schema,f,Snapshot(t,new[]{"4","8","text"}));
        cells.Clear();rows.Clear();
        Assert.Equal(2,result.Footer.Rows[0].Cells.Count);
        Assert.Equal("جمع کل",result.Cells[0].Value);
        Assert.Equal((0,0,2),(result.Cells[0].Row,result.Cells[0].Column,result.Cells[0].ColSpan));
        Assert.Equal((0,2,1),(result.Cells[1].Row,result.Cells[1].Column,result.Cells[1].ColSpan));
        Assert.Equal("4",result.Cells[1].Value);
        Assert.Throws<NotSupportedException>(()=>((IList<TableFooterCell>)result.Footer.Rows[0].Cells).Clear());
    }

    [Fact]
    public void RejectsMalformedFooterAndUnsupportedAggregateBindings()
    {
        var x=Setup();var t=x.Table;var cell=Aggregate(t,"sum");var f=Footer(t,cell);var s=Snapshot(t);
        foreach(var bad in new[]{
            f with{ContractVersion=2},f with{TableGuid=Guid.NewGuid()},f with{DatasetGuid=Guid.NewGuid()},f with{Scope="all"},
            f with{Rows=Array.Empty<TableFooterRow>()},f with{Rows=Enumerable.Repeat(f.Rows[0],9).ToArray()},
            Footer(t,cell with{CellGuid=Guid.Empty}),Footer(t,cell with{ColSpan=0}),Footer(t,cell with{ColSpan=2}),
            Footer(t,cell with{ColSpan=4}),Footer(t,cell with{StartColumnGuid=t.Columns[1].ColumnGuid}),
            Footer(t,cell,cell),Footer(t,cell with{ValueColumnGuid=Guid.NewGuid()}),
            Footer(t,cell with{ValueColumnGuid=t.Columns[2].ColumnGuid}),Footer(t,cell with{DenominatorColumnGuid=t.Columns[1].ColumnGuid}),
            Footer(t,cell with{Operation="percent"}),Footer(t,cell with{Operation="countRows"}),
            Footer(t,cell with{Operation="eval"}),Footer(t,cell with{Label="invalid"}),
            Footer(t,cell with{Kind="blank"}),Footer(t,cell with{Kind="label",Label="x"})
        })Assert.Throws<ServiceExeption>(()=>Evaluate(x,bad,s));
        var blank=new TableFooterCell(Guid.NewGuid(),t.Columns[0].ColumnGuid,3,"blank");
        Assert.Null(Assert.Single(Evaluate(x,Footer(t,blank),s)));
    }

    [Fact]
    public void RejectsMalformedNumericRowsAndResourceLimitViolations()
    {
        var x=Setup(Field(1,48,3),Field(2,106,5,2));var t=x.Table;
        var f=Footer(t,Aggregate(t,"sum"),Aggregate(t,"sum",1));
        foreach(var bad in new[]{"256","-1","1.0","1e1"," 1","1,0","","+1"})
            Assert.Throws<ServiceExeption>(()=>Evaluate(x,f,Snapshot(t,new[]{bad,"1.00"})));
        foreach(var bad in new[]{"1000.00","1.001","1.","1.2.3","NaN"})
            Assert.Throws<ServiceExeption>(()=>Evaluate(x,f,Snapshot(t,new[]{"1",bad})));
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,f,Snapshot(t,new[]{"1"})));
        var many=Enumerable.Repeat(new[]{"1","1"},101).ToArray();
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,f,Snapshot(t,many)));
        var complete=f with{Scope="dataset"};
        Assert.Equal("101",Evaluate(x,complete,Snapshot(t,many) with{Scope="dataset",Complete=true})[0]);
        Assert.Throws<ServiceExeption>(()=>Evaluate(x,complete,Snapshot(t,Enumerable.Repeat(new[]{"1","1"},10001).ToArray()) with{Scope="dataset",Complete=true}));
    }
    [Fact]
    public async Task StreamingMatchesExistingExactArithmeticAndVisibleRowsSemantics()
    {
        var x=Setup(Field(1,127,19),Field(2,106,28,8));var t=x.Table;
        var footer=Footer(t,Aggregate(t,"sum"),Aggregate(t,"sum",1),Aggregate(t,"avg",1),
            Aggregate(t,"percent",1,0),Aggregate(t,"min",1),Aggregate(t,"max",1),
            Aggregate(t,"count",1),Aggregate(t,"countRows",null));
        var rows=new string?[][]{
            new[]{"9223372036854775807","99999999999999999999.99999999"},
            new[]{"9223372036854775807","99999999999999999999.99999998"},
            new string?[]{null,null}
        };
        async Task<long> Read(Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct)
        {
            foreach(var row in rows)await sink(row,ct);
            return rows.LongLength;
        }
        foreach(var scope in new[]{"visibleRows","dataset"})
        {
            var f=footer with{Scope=scope};
            var expected=ReportTableFooterContract.Evaluate(t,x.Schema,f,new(t.DatasetGuid,scope,null,true,rows));
            var actual=await ReportTableFooterContract.EvaluateStreaming(t,x.Schema,f,Read);
            Assert.Equal(expected.Cells.ToArray(),actual.Cells.ToArray());
        }
        var dataset=footer with{Scope="dataset"};
        var empty=await ReportTableFooterContract.EvaluateStreaming(t,x.Schema,dataset,(sink,ct)=>Task.FromResult(0L));
        Assert.Equal(new string?[]{null,null,null,null,null,null,"0","0"},empty.Cells.Select(c=>c.Value));
    }

    [Fact]
    public async Task StreamingRejectsInvalidRowsCountsGroupScopeAndCancellation()
    {
        var x=Setup();var t=x.Table;
        var f=Footer(t,Aggregate(t,"sum")) with{Scope="dataset"};
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableFooterContract.EvaluateStreaming(t,x.Schema,f,
            async(sink,ct)=>{await sink(new[]{"NaN","1","a"},ct);return 1;}));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableFooterContract.EvaluateStreaming(t,x.Schema,f,
            async(sink,ct)=>{await sink(new[]{"1"},ct);return 1;}));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableFooterContract.EvaluateStreaming(t,x.Schema,f,
            async(sink,ct)=>{await sink(new[]{"1","2","a"},ct);return 2;}));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableFooterContract.EvaluateStreaming(t,x.Schema,
            f with{Scope="group",GroupGuid=Guid.NewGuid()},(sink,ct)=>Task.FromResult(0L)));
        using var cancel=new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>ReportTableFooterContract.EvaluateStreaming(t,x.Schema,f,
            async(sink,ct)=>{await sink(new[]{"1","2","a"},ct);cancel.Cancel();return 1;},cancel.Token));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ReportTableFooterContract.EvaluateStreaming(t,x.Schema,f,
            async(sink,ct)=>{await sink(new[]{"1","2","a"},ct);throw new InvalidOperationException("post-validation failed");}));
    }

    [Fact]
    public async Task AggregatesOneHundredThousandPrivateSpoolRowsWithoutLegacyRowCap()
    {
        var root=Directory.CreateTempSubdirectory("report-streaming-footer-").FullName;
        try
        {
            var config=new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string,string?>{
                    ["ReportExport:Jobs:Spool:Enabled"]="true",
                    ["ReportExport:Jobs:Spool:Root"]=root
                }).Build();
            var x=Setup(Field(1,106,28,8),Field(2,56),Field(3,231,0));var t=x.Table;
            var footer=Footer(t,Aggregate(t,"sum"),Aggregate(t,"count"),Aggregate(t,"countRows",null),
                Aggregate(t,"avg"),Aggregate(t,"min"),Aggregate(t,"max"),Aggregate(t,"percent",0,1),Aggregate(t,"count",2));
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            await using(var spool=await storage.Capture(3,async(sink,ct)=>{
                for(var i=1;i<=100_000;i++)
                    await sink(new string?[]{i%2==0?null:"12.34000000","2",i%2==0?"":null},ct);
                return 100_000;
            }))
            {
                var dataset=new Infrastructure.Services.IndependentSpooledDataset(
                    new IndependentStreamingDataset(x.Schema.DatasetGuid,"آزمایش",x.Schema.Columns),spool);
                var result=await dataset.EvaluateFooter(new(t,footer with{Scope="dataset"}));
                Assert.Equal(new[]{"617000","50000","100000","12.34","12.34","12.34","308.5","50000"},result.Cells.Select(c=>c.Value));
                var visible=await dataset.EvaluateFooter(new(t,footer));
                Assert.Equal(new[]{"617","50","100","12.34","12.34","12.34","308.5","50"},visible.Cells.Select(c=>c.Value));
                await Assert.ThrowsAsync<ServiceExeption>(()=>dataset.EvaluateFooter(new(t with{DatasetGuid=Guid.NewGuid()},footer)));
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

}
