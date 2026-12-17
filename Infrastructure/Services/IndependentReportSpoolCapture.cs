using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

public sealed record IndependentSpooledDataset(IndependentStreamingDataset Dataset,IndependentExportRowSpool Rows)
{
    // Private evaluation over this exact verified dataset, not projected output
    // columns or the truncated preview. Group membership is not inferred here.
    public Task<EvaluatedTableFooter> EvaluateFooter(IndependentTableDesign table,CancellationToken ct=default)
    {
        if(table==null||table.Table==null||table.Footer==null||table.Grouping!=null||
            table.Table.DatasetGuid!=Dataset.DatasetGuid||Rows.Columns!=Dataset.Columns.Count)
            throw IndependentExportRowSpoolStorage.Denied();
        return ReportTableFooterContract.EvaluateStreaming(table.Table,
            new IndependentDatasetSchema(Dataset.DatasetGuid,Dataset.Columns),table.Footer,Rows.Replay,ct);
    }

    // The consumer must keep subtotals private until every replay succeeds.
    public Task<long> EvaluateGroups(IndependentTableDesign table,
        Func<TableStreamingGroupSubtotal,CancellationToken,ValueTask> sink,
        int batchSize=ReportTableGroupingContract.MaxGroups,CancellationToken ct=default)
    {
        if(table==null||table.Table==null||table.Footer==null||table.Grouping==null||
            table.Table.DatasetGuid!=Dataset.DatasetGuid||Rows.Columns!=Dataset.Columns.Count)
            throw IndependentExportRowSpoolStorage.Denied();
        return ReportTableGroupingContract.EvaluateStreaming(table.Table,
            new IndependentDatasetSchema(Dataset.DatasetGuid,Dataset.Columns),table.Grouping,table.Footer,
            Rows.Rows,Rows.Replay,sink,batchSize,ct);
    }
}

// One private snapshot owns every dataset handle. No partial result is returned
// if any dataset or final metadata check fails. Consumers must finish replay
// before disposal; do not retain individual handles beyond this snapshot.
public sealed class IndependentSpooledReport(IndependentStreamingReport report,
    IReadOnlyList<IndependentSpooledDataset> datasets):IAsyncDisposable
{
    public IndependentStreamingReport Report {get;}=report;
    public IReadOnlyList<IndependentSpooledDataset> Datasets {get;}=Array.AsReadOnly(datasets.ToArray());
    public long Bytes=>Datasets.Sum(d=>d.Rows.Bytes);
    public ValueTask DisposeAsync()=>Release(Datasets);

    internal static async ValueTask Release(IEnumerable<IndependentSpooledDataset> items)
    {
        List<Exception>? errors=null;
        foreach(var item in items)
        {
            try{await item.Rows.DisposeAsync();}
            catch(Exception ex){(errors??=new()).Add(ex);}
        }
        if(errors!=null)throw new AggregateException(errors);
    }
}

public sealed class IndependentReportSpoolCapture(IndependentReportStreamingSource source,
    IndependentExportRowSpoolStorage storage,IConfiguration configuration)
{
    public Task<IndependentSpooledReport> Capture(Guid id,Guid? expectedRevision,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
        =>CaptureCore((consume,token)=>source.Capture(id,expectedRevision,supplied,consume,token),ct);

    public Task<IndependentSpooledReport> CapturePinned(IndependentExportJobRequest request,CancellationToken ct=default)
        =>CaptureCore((consume,token)=>source.CapturePinned(request,consume,token),ct);

    private async Task<IndependentSpooledReport> CaptureCore(
        Func<Func<IndependentStreamingDataset,IndependentDatasetRead,CancellationToken,Task>,CancellationToken,Task<IndependentStreamingReport>> capture,
        CancellationToken ct)
    {
        var max=configuration.GetValue("ReportExport:Jobs:Spool:MaxReportBytes",4_000_000_000L);
        if(max<1||max>1_000_000_000_000L)throw IndependentExportRowSpoolStorage.Denied();
        var datasets=new List<IndependentSpooledDataset>();
        long remaining=max;
        try
        {
            var report=await capture(async(dataset,read,token)=>{
                if(datasets.Count(d=>!d.Dataset.Calculated)>=8||datasets.Any(d=>d.Dataset.DatasetGuid==dataset.DatasetGuid)||dataset.Calculated)
                    throw IndependentExportRowSpoolStorage.Denied();
                var spool=await storage.CaptureWithin(dataset.Columns.Count,(sink,t)=>read(sink,t),remaining,token);
                datasets.Add(new(dataset,spool));
                remaining-=spool.Bytes;
                // Replay the exact authorized spool: never re-query SQL for calculations.
                foreach(var section in dataset.ExpressionOutputs??Array.Empty<IndependentExpressionExport>())
                {
                    if(datasets.Count>=IndependentExpressionExportPresentation.MaxSections||!section.Dataset.Calculated||
                        datasets.Any(d=>d.Dataset.DatasetGuid==section.Dataset.DatasetGuid))throw IndependentExportRowSpoolStorage.Denied();
                    var computed=await storage.CaptureWithin(section.Dataset.Columns.Count,
                        (sink,t)=>section.Render(spool.Rows,spool.Replay,sink,t),remaining,token);
                    datasets.Add(new(section.Dataset,computed));
                    remaining-=computed.Bytes;
                }
            },ct);
            ct.ThrowIfCancellationRequested();
            return new(report,datasets);
        }
        catch
        {
            await IndependentSpooledReport.Release(datasets);
            throw;
        }
    }
}
