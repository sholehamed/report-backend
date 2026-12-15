using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Internal optimized grouping path. All subtotal output is provisional until
// completion; the original captured dataset remains available for rendering.
public sealed class IndependentExternalGroupEvaluator(IndependentExportExternalSort sort,IConfiguration configuration)
{
    public async Task<long> Evaluate(IndependentSpooledDataset dataset,IndependentTableDesign table,
        Func<TableStreamingGroupSubtotal,CancellationToken,ValueTask> sink,CancellationToken ct=default)
    {
        void RequireEnabled()
        {
            if(!configuration.GetValue<bool>("ReportExport:Jobs:Spool:Sort:Enabled"))
                throw IndependentExportRowSpoolStorage.Denied();
        }
        RequireEnabled();ct.ThrowIfCancellationRequested();
        var seconds=configuration.GetValue("ReportExport:Jobs:Spool:Sort:TimeoutSeconds",600);
        if(dataset==null||table==null||table.Table==null||table.Footer==null||table.Grouping==null||sink==null||
            table.Table.DatasetGuid!=dataset.Dataset.DatasetGuid||dataset.Rows.Columns!=dataset.Dataset.Columns.Count||
            table.Footer.Scope!="group"||table.Footer.GroupGuid!=table.Grouping.GroupingGuid||seconds is <10 or >3600)
            throw IndependentExportRowSpoolStorage.Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            var token=budget.Token;
            var schema=new IndependentDatasetSchema(dataset.Dataset.DatasetGuid,dataset.Dataset.Columns);
            var layout=ReportTableLayoutContract.Compile(table.Table,schema).Layout;
            var grouping=ReportTableGroupingContract.Freeze(layout,schema,table.Grouping);
            // Validate footer before allocating sort files.
            _=ReportTableFooterContract.Evaluate(layout,schema,table.Footer,
                new TableFooterSnapshot(schema.DatasetGuid,"group",grouping.GroupingGuid,true,
                    Array.Empty<IReadOnlyList<string?>>()));
            var ordinals=grouping.KeyColumnGuids.Select(id=>layout.Columns.Single(c=>c.ColumnGuid==id).Field.Ordinal-1).ToArray();
            await using var ordered=await sort.Sort(dataset.Rows,ordinals,token);
            var count=await ReportTableGroupingContract.EvaluateSortedStreaming(layout,schema,grouping,table.Footer,
                ordered.Rows,ordered.Replay,async(group,t)=>{
                    RequireEnabled();
                    await sink(group,t);
                },token);
            RequireEnabled();token.ThrowIfCancellationRequested();
            return count;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested)
        {throw IndependentExportRowSpoolStorage.Denied();}
    }
}
