using Microsoft.Extensions.Configuration;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportTableGroupingContractTests
{
    private static (ReportTableLayout Table,IndependentDatasetSchema Schema,TableGrouping Grouping,ReportTableFooter Footer) Setup()
    {
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),new CustomQueryVerifiedColumn[]{
            new(1,"عنوان",231,"nvarchar(100)",200,0,0,true),
            new(2,"تعداد",56,"int",4,10,0,true),
            new(3,"کل",56,"int",4,10,0,true)
        });
        var cols=schema.Columns.Select(c=>new TableLayoutColumn(Guid.NewGuid(),TableLayoutField.From(c),120,"start")).ToArray();
        var table=new ReportTableLayout(1,Guid.NewGuid(),schema.DatasetGuid,cols,
            cols.Select(c=>new TableHeaderNode(Guid.NewGuid(),"عنوان",c.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray(),true);
        var grouping=new TableGrouping(1,Guid.NewGuid(),new[]{cols[0].ColumnGuid});
        TableFooterRow Row(string op,Guid? value=null,Guid? denominator=null)=>new(new[]{
            new TableFooterCell(Guid.NewGuid(),cols[0].ColumnGuid,3,"aggregate",Operation:op,ValueColumnGuid:value,DenominatorColumnGuid:denominator)
        });
        var footer=new ReportTableFooter(1,table.TableGuid,table.DatasetGuid,"group",grouping.GroupingGuid,new[]{
            Row("countRows"),Row("sum",cols[1].ColumnGuid),Row("percent",cols[1].ColumnGuid,cols[2].ColumnGuid)
        });
        return (table,schema,grouping,footer);
    }
    private static TableFooterSnapshot Snapshot(ReportTableLayout table,params string?[][] rows)
        =>new(table.DatasetGuid,"dataset",null,true,rows);

    [Fact]
    public void SeparatesNullEmptyCaseAndComputesWeightedGroupTotals()
    {
        var x=Setup();
        var rows=Snapshot(x.Table,new[]{"a","10","20"},new[]{"a","9","180"},new[]{"A","1","2"},
            new string?[]{null,"5","0"},new[]{"","2","4"},new string?[]{"a",null,null});
        var result=ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,rows);
        Assert.Equal(new string?[]{null,"","A","a"},result.Select(g=>Assert.Single(g.Key)));
        Assert.Equal(new[]{1,1,1,3},result.Select(g=>g.RowCount));
        Assert.Equal(new string?[]{"1","5",null},result[0].Cells.Select(c=>c.Value));
        Assert.Equal(new[]{"3","19","9.5"},result[3].Cells.Select(c=>c.Value));
        var reverse=ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            rows with{Rows=rows.Rows.Reverse().ToArray()});
        Assert.Equal(result.SelectMany(g=>g.Key).ToArray(),reverse.SelectMany(g=>g.Key).ToArray());
        Assert.Equal(result.SelectMany(g=>g.Cells).ToArray(),reverse.SelectMany(g=>g.Cells).ToArray());
    }

    [Fact]
    public void CompositeKeysAreOrderedAndFrozenWithoutDelimiterCollisions()
    {
        var x=Setup();
        var ids=new[]{x.Table.Columns[0].ColumnGuid,x.Table.Columns[1].ColumnGuid};
        var grouping=x.Grouping with{KeyColumnGuids=ids};
        var frozen=ReportTableGroupingContract.Freeze(x.Table,x.Schema,grouping);
        ids[0]=Guid.Empty;
        var groups=ReportTableGroupingContract.Evaluate(x.Table,x.Schema,frozen,x.Footer,
            Snapshot(x.Table,new[]{"x|1","2","4"},new[]{"x","12","24"},new[]{"x","2","4"},new[]{"x","2","8"}));
        Assert.Equal(3,groups.Count);
        Assert.Equal(new string?[]{"x","12"},groups[0].Key);
        Assert.Equal(new string?[]{"x","2"},groups[1].Key);
        Assert.Equal(2,groups[1].RowCount);
        Assert.Equal("4",groups[1].Cells[1].Value);
        Assert.Equal(new string?[]{"x|1","2"},groups[2].Key);
        Assert.Throws<NotSupportedException>(()=>((IList<Guid>)frozen.KeyColumnGuids).Clear());
    }

    [Fact]
    public void RequiresCompleteMatchingDatasetAndValidGroupingTemplate()
    {
        var x=Setup();var rows=Snapshot(x.Table,new[]{"a","1","2"});
        foreach(var bad in new[]{
            rows with{Complete=false},rows with{Scope="visibleRows"},rows with{Scope="group",GroupGuid=x.Grouping.GroupingGuid},
            rows with{DatasetGuid=Guid.NewGuid()},rows with{GroupGuid=Guid.NewGuid()},rows with{Rows=new[]{new[]{"a"}}}
        })Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,bad));
        foreach(var bad in new[]{
            x.Grouping with{ContractVersion=2},x.Grouping with{GroupingGuid=Guid.Empty},
            x.Grouping with{KeyColumnGuids=Array.Empty<Guid>()},
            x.Grouping with{KeyColumnGuids=new[]{Guid.NewGuid()}},
            x.Grouping with{KeyColumnGuids=new[]{x.Grouping.KeyColumnGuids[0],x.Grouping.KeyColumnGuids[0]}}
        })Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,bad,x.Footer,rows));
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,
            x.Footer with{GroupGuid=Guid.NewGuid()},rows));
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,
            x.Footer with{Scope="dataset",GroupGuid=null},rows));
        Assert.Empty(ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,Snapshot(x.Table)));
    }

    [Fact]
    public void RejectsUnsupportedGroupingTypesAndDuplicateUnderlyingOrdinals()
    {
        var x=Setup();
        var schema=x.Schema with{Columns=x.Schema.Columns.Select(c=>c.Ordinal==1?c with{SqlType=62}:c).ToArray()};
        var table=x.Table with{Columns=x.Table.Columns.Select(c=>c.Field.Ordinal==1?c with{Field=TableLayoutField.From(schema.Columns[0])}:c).ToArray()};
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Freeze(table,schema,x.Grouping));
        var duplicate=x.Table.Columns[1] with{Field=x.Table.Columns[0].Field};
        table=x.Table with{Columns=new[]{x.Table.Columns[0],duplicate,x.Table.Columns[2]}};
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Freeze(table,x.Schema,
            x.Grouping with{KeyColumnGuids=new[]{table.Columns[0].ColumnGuid,table.Columns[1].ColumnGuid}}));
    }

    [Fact]
    public void RejectsResourceOverflowAndCancellationWithoutPartialResult()
    {
        var x=Setup();
        var rows=Enumerable.Range(0,256).Select(i=>new[]{i.ToString(),"1","2"}).ToArray();
        Assert.Equal(256,ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,Snapshot(x.Table,rows)).Count);
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            Snapshot(x.Table,rows.Append(new[]{"overflow","1","2"}).ToArray())));
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            Snapshot(x.Table,new[]{new string('x',257),"1","2"})));
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            Snapshot(x.Table,Enumerable.Repeat(new[]{"same","1","2"},10001).ToArray())));
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            Snapshot(x.Table,rows),cts.Token));
    }
    [Fact]
    public void BoundsSubtotalCellCountEvenBelowGroupCountLimit()
    {
        var x=Setup();
        // Repeated display columns have separate IDs, but one actual grouping key.
        var cols=Enumerable.Range(0,33).Select(_=>new TableLayoutColumn(Guid.NewGuid(),
            TableLayoutField.From(x.Schema.Columns[0]),120,"start")).ToArray();
        var table=x.Table with{Columns=cols,Headers=cols.Select(col=>
            new TableHeaderNode(Guid.NewGuid(),"عنوان",col.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray()};
        var grouping=x.Grouping with{KeyColumnGuids=new[]{cols[0].ColumnGuid}};
        var footer=x.Footer with{Rows=new[]{new TableFooterRow(cols.Select(col=>
            new TableFooterCell(Guid.NewGuid(),col.ColumnGuid,1,"blank")).ToArray())}};
        var rows=Enumerable.Range(0,248).Select(i=>new[]{i.ToString(),"1","2"}).ToArray();
        Assert.Equal(248,ReportTableGroupingContract.Evaluate(table,x.Schema,grouping,footer,Snapshot(table,rows)).Count);
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(table,x.Schema,grouping,footer,
            Snapshot(table,rows.Append(new[]{"overflow","1","2"}).ToArray())));
    }

    [Fact]
    public async Task StreamingBatchesPreserveExactOrdinalKeysAndWeightedTotalsAcrossEvictions()
    {
        var x=Setup();
        // Descending/disordered keys deliberately force eviction of previously
        // accumulated keys. The later replay must recover every member.
        var rows=new string?[][]{
            new[]{"z","5","10"},new[]{"a","10","20"},new[]{"z","6","30"},
            new[]{"A","1","2"},new string?[]{null,"5","0"},new[]{"","2","4"},
            new[]{"a","9","180"},new string?[]{"a",null,null},new[]{"z","7","20"},
            new[]{"x|1","3","6"},new[]{"x","12","24"},new[]{"x","2","8"}
        };
        var grouping=x.Grouping with{KeyColumnGuids=new[]{x.Table.Columns[0].ColumnGuid,x.Table.Columns[1].ColumnGuid}};
        var expected=ReportTableGroupingContract.Evaluate(x.Table,x.Schema,grouping,x.Footer,Snapshot(x.Table,rows));
        foreach(var batch in new[]{1,2,3,256})
        {
            int passes=0;
            async Task<long> Replay(Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct)
            {
                passes++;
                foreach(var row in rows)await sink(row,ct);
                return rows.LongLength;
            }
            var actual=new List<TableStreamingGroupSubtotal>();
            var count=await ReportTableGroupingContract.EvaluateStreaming(x.Table,x.Schema,grouping,x.Footer,rows.LongLength,Replay,
                (group,ct)=>{actual.Add(group);return ValueTask.CompletedTask;},batch);
            Assert.Equal((long)expected.Count,count);
            Assert.Equal((expected.Count+batch-1)/batch,passes);
            for(var i=0;i<expected.Count;i++)
            {
                Assert.Equal(expected[i].Key.ToArray(),actual[i].Key.ToArray());
                Assert.Equal((long)expected[i].RowCount,actual[i].RowCount);
                Assert.Equal(expected[i].Cells.ToArray(),actual[i].Cells.ToArray());
            }
        }
        // Single-key aggregation exercises repeated keys and weighted ratios.
        var singleExpected=ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,Snapshot(x.Table,rows));
        var singleActual=new List<TableStreamingGroupSubtotal>();
        await ReportTableGroupingContract.EvaluateStreaming(x.Table,x.Schema,x.Grouping,x.Footer,rows.LongLength,
            async(sink,ct)=>{foreach(var row in rows)await sink(row,ct);return rows.LongLength;},
            (group,ct)=>{singleActual.Add(group);return ValueTask.CompletedTask;},2);
        Assert.Equal(singleExpected.SelectMany(g=>g.Cells).ToArray(),singleActual.SelectMany(g=>g.Cells).ToArray());
        Assert.Equal(singleExpected.Select(g=>(long)g.RowCount),singleActual.Select(g=>g.RowCount));
    }

    [Fact]
    public async Task StreamingRejectsIncompleteReplaysMalformedKeysAndCancellation()
    {
        var x=Setup();
        ValueTask Ignore(TableStreamingGroupSubtotal group,CancellationToken ct)=>ValueTask.CompletedTask;
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableGroupingContract.EvaluateStreaming(x.Table,x.Schema,x.Grouping,x.Footer,1,
            (sink,ct)=>Task.FromResult(0L),Ignore));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableGroupingContract.EvaluateStreaming(x.Table,x.Schema,x.Grouping,x.Footer,1,
            async(sink,ct)=>{await sink(new[]{new string('x',257),"1","2"},ct);return 1;},Ignore));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableGroupingContract.EvaluateStreaming(x.Table,x.Schema,x.Grouping,x.Footer,1,
            async(sink,ct)=>{await sink(new[]{"x","NaN","2"},ct);return 1;},Ignore));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableGroupingContract.EvaluateStreaming(x.Table,x.Schema,x.Grouping,x.Footer,0,
            (sink,ct)=>Task.FromResult(0L),Ignore,0));
        Assert.Equal(0L,await ReportTableGroupingContract.EvaluateStreaming(x.Table,x.Schema,x.Grouping,x.Footer,0,
            (sink,ct)=>Task.FromResult(0L),Ignore));
        using var cancel=new CancellationTokenSource();
        int delivered=0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>ReportTableGroupingContract.EvaluateStreaming(x.Table,x.Schema,x.Grouping,x.Footer,2,
            async(sink,ct)=>{await sink(new[]{"a","1","2"},ct);await sink(new[]{"b","2","4"},ct);return 2;},
            (group,ct)=>{delivered++;cancel.Cancel();return ValueTask.CompletedTask;},1,cancel.Token));
        Assert.Equal(1,delivered);
        // A later failure invalidates every earlier provisional subtotal.
        int passes=0;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ReportTableGroupingContract.EvaluateStreaming(x.Table,x.Schema,x.Grouping,x.Footer,2,
            async(sink,ct)=>{
                if(++passes==2)throw new InvalidOperationException("fixture replay failed");
                await sink(new[]{"a","1","2"},ct);await sink(new[]{"b","2","4"},ct);return 2;
            },Ignore,1));
        Assert.Equal(2,passes);
    }

    [Fact]
    public async Task StreamsLargeSpoolAndMoreDistinctGroupsThanLegacyLimit()
    {
        var root=Directory.CreateTempSubdirectory("report-group-spool-").FullName;
        try
        {
            var config=new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string,string?>{
                    ["ReportExport:Jobs:Spool:Enabled"]="true",
                    ["ReportExport:Jobs:Spool:Root"]=root
                }).Build();
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var x=Setup();
            var table=new IndependentTableDesign(x.Table,x.Footer,x.Grouping);
            // 100k rows across 5 keys, with batch size 2 to exercise multiple passes.
            await using(var spool=await storage.Capture(3,async(sink,ct)=>{
                for(var i=0;i<100_000;i++)
                    await sink(new[]{(4-i%5).ToString(System.Globalization.CultureInfo.InvariantCulture),"3","12"},ct);
                return 100_000;
            }))
            {
                var dataset=new Infrastructure.Services.IndependentSpooledDataset(
                    new IndependentStreamingDataset(x.Schema.DatasetGuid,"گروه‌ها",x.Schema.Columns),spool);
                long next=0;
                Assert.Equal(5L,await dataset.EvaluateGroups(table,(group,ct)=>{
                    Assert.Equal(next.ToString(System.Globalization.CultureInfo.InvariantCulture),Assert.Single(group.Key));
                    Assert.Equal(20_000L,group.RowCount);
                    Assert.Equal(new[]{"20000","60000","25"},group.Cells.Select(c=>c.Value));
                    next++;
                    return ValueTask.CompletedTask;
                },2));
                Assert.Equal(5L,next);
            }
            // Distinct groups beyond the original 256-group guard. No full result
            // population is retained: consume and verify one subtotal at a time.
            await using(var spool=await storage.Capture(3,async(sink,ct)=>{
                for(var i=599;i>=0;i--)
                    await sink(new[]{i.ToString("D4",System.Globalization.CultureInfo.InvariantCulture),"2","4"},ct);
                for(var i=0;i<600;i++)
                    await sink(new[]{i.ToString("D4",System.Globalization.CultureInfo.InvariantCulture),"3","6"},ct);
                return 1200;
            }))
            {
                var dataset=new Infrastructure.Services.IndependentSpooledDataset(
                    new IndependentStreamingDataset(x.Schema.DatasetGuid,"گروه‌ها",x.Schema.Columns),spool);
                int next=0;
                Assert.Equal(600L,await dataset.EvaluateGroups(table,(group,ct)=>{
                    Assert.Equal(next.ToString("D4",System.Globalization.CultureInfo.InvariantCulture),Assert.Single(group.Key));
                    Assert.Equal(2L,group.RowCount);
                    Assert.Equal(new[]{"2","5","50"},group.Cells.Select(c=>c.Value));
                    next++;
                    return ValueTask.CompletedTask;
                }));
                Assert.Equal(600,next);
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ExternalSortMergesManyRunsAndAggregatesHighCardinalityInOnePass()
    {
        var root=Directory.CreateTempSubdirectory("report-external-group-").FullName;
        try
        {
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["ReportExport:Jobs:Spool:Enabled"]="true",
                ["ReportExport:Jobs:Spool:Root"]=root,
                ["ReportExport:Jobs:Spool:Sort:Enabled"]="true",
                ["ReportExport:Jobs:Spool:Sort:MaxRunRows"]="127"
            }).Build();
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var sorter=new Infrastructure.Services.IndependentExportExternalSort(storage,config);
            var evaluator=new Infrastructure.Services.IndependentExternalGroupEvaluator(sorter,config);
            var x=Setup();
            var table=new IndependentTableDesign(x.Table,x.Footer,x.Grouping);
            await using(var spool=await storage.Capture(3,async(sink,ct)=>{
                for(var i=4999;i>=0;i--)
                    await sink(new[]{i.ToString("D4",System.Globalization.CultureInfo.InvariantCulture),"2","4"},ct);
                for(var i=0;i<5000;i++)
                    await sink(new[]{i.ToString("D4",System.Globalization.CultureInfo.InvariantCulture),"3","6"},ct);
                return 10000;
            }))
            {
                var dataset=new Infrastructure.Services.IndependentSpooledDataset(
                    new IndependentStreamingDataset(x.Schema.DatasetGuid,"گروه‌ها",x.Schema.Columns),spool);
                long next=0;
                Assert.Equal(5000L,await evaluator.Evaluate(dataset,table,(group,ct)=>{
                    Assert.Equal(next.ToString("D4",System.Globalization.CultureInfo.InvariantCulture),Assert.Single(group.Key));
                    Assert.Equal(2L,group.RowCount);
                    Assert.Equal(new[]{"2","5","50"},group.Cells.Select(c=>c.Value));
                    next++;
                    return ValueTask.CompletedTask;
                }));
                Assert.Equal(5000L,next);
                // All temporary runs must have been disposed; original order is intact.
                long index=0;
                Assert.Equal(10000L,await spool.Replay((row,ct)=>{
                    var key=index<5000?4999-index:index-5000;
                    Assert.Equal(key.ToString("D4",System.Globalization.CultureInfo.InvariantCulture),row[0]);
                    Assert.Equal(index<5000?"2":"3",row[1]);
                    index++;
                    return ValueTask.CompletedTask;
                }));
                config["ReportExport:Jobs:Spool:Sort:MaxWorkingBytes"]="16";
                await Assert.ThrowsAsync<ServiceExeption>(()=>sorter.Sort(spool,new[]{0}));
                config["ReportExport:Jobs:Spool:Sort:MaxWorkingBytes"]=null;
                config["ReportExport:Jobs:Spool:Sort:Enabled"]="false";
                await Assert.ThrowsAsync<ServiceExeption>(()=>sorter.Sort(spool,new[]{0}));
                config["ReportExport:Jobs:Spool:Sort:Enabled"]="true";
                using var cancel=new CancellationTokenSource();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>evaluator.Evaluate(dataset,table,(group,ct)=>{
                    cancel.Cancel();return ValueTask.CompletedTask;
                },cancel.Token));
                Assert.Equal(10000L,await spool.Replay((row,ct)=>ValueTask.CompletedTask));
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ExternalSortPreservesNullEmptyCompositeKeysAndStableTies()
    {
        var root=Directory.CreateTempSubdirectory("report-external-order-").FullName;
        try
        {
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["ReportExport:Jobs:Spool:Enabled"]="true",
                ["ReportExport:Jobs:Spool:Root"]=root,
                ["ReportExport:Jobs:Spool:Sort:Enabled"]="true",
                ["ReportExport:Jobs:Spool:Sort:MaxRunRows"]="2"
            }).Build();
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var sorter=new Infrastructure.Services.IndependentExportExternalSort(storage,config);
            var rows=new string?[][]{
                new[]{"a","1","1"},new[]{"","2","2"},new string?[]{null,"1","3"},
                new[]{"A","1","4"},new[]{"a","1","5"},new[]{"a","0","6"},new[]{"الف","1","7"},
                new string?[]{null,"1","8"},new[]{"a","1","9"}
            };
            await using(var source=await storage.Capture(3,async(sink,ct)=>{
                foreach(var row in rows)await sink(row,ct);
                return rows.LongLength;
            }))
            {
                await using(var sorted=await sorter.Sort(source,new[]{0,1}))
                {
                    Assert.Equal(source.Rows,sorted.Rows);Assert.Equal(source.Bytes,sorted.Bytes);
                    var actual=new List<string?>();
                    await sorted.Replay((row,ct)=>{actual.Add(row[2]);return ValueTask.CompletedTask;});
                    Assert.Equal(new[]{"3","8","2","4","6","1","5","9","7"},actual);
                }
                // Insufficient space for a merge, after successful initial runs.
                config["ReportExport:Jobs:Spool:Sort:MaxWorkingBytes"]="65";
                await Assert.ThrowsAsync<ServiceExeption>(()=>sorter.Sort(source,new[]{0,1}));
                Assert.Equal(rows.LongLength,await source.Replay((row,ct)=>ValueTask.CompletedTask));
            }
            config["ReportExport:Jobs:Spool:Sort:MaxWorkingBytes"]=null;
            await using(var empty=await storage.Capture(3,(sink,ct)=>Task.FromResult(0L)))
            await using(var sortedEmpty=await sorter.Sort(empty,new[]{0}))
            {
                Assert.Equal(0L,sortedEmpty.Rows);Assert.Equal(0L,sortedEmpty.Bytes);
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task SortedAggregationRejectsOutOfOrderOrIncompleteInput()
    {
        var x=Setup();
        ValueTask Ignore(TableStreamingGroupSubtotal group,CancellationToken ct)=>ValueTask.CompletedTask;
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableGroupingContract.EvaluateSortedStreaming(
            x.Table,x.Schema,x.Grouping,x.Footer,2,async(sink,ct)=>{
                await sink(new[]{"b","1","2"},ct);await sink(new[]{"a","1","2"},ct);return 2;
            },Ignore));
        await Assert.ThrowsAsync<ServiceExeption>(()=>ReportTableGroupingContract.EvaluateSortedStreaming(
            x.Table,x.Schema,x.Grouping,x.Footer,2,async(sink,ct)=>{
                await sink(new[]{"a","1","2"},ct);return 1;
            },Ignore));
        Assert.Equal(0L,await ReportTableGroupingContract.EvaluateSortedStreaming(
            x.Table,x.Schema,x.Grouping,x.Footer,0,(sink,ct)=>Task.FromResult(0L),Ignore));
    }

}
