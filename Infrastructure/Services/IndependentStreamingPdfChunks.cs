using System.Text.Json;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Build bounded independent presentation documents from a stable private spool.
// The consumer must await each chunk and discard every result on any failure.
// No PDF byte concatenation, browser launch or public response in this layer.
public sealed class IndependentStreamingPdfChunks(IndependentExternalGroupEvaluator groups,IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private sealed record Plan(IndependentSpooledDataset Data,IndependentTableDesign? Table,
        IndependentPdfDataset Shape,int[] Ordinals,string[] KeyLabels);

    public async Task<long> Produce(IndependentSpooledReport snapshot,
        Func<IndependentPdfDocument,CancellationToken,ValueTask> sink,CancellationToken ct=default)
    {
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if(!configuration.GetValue<bool>("ReportExport:Jobs:StreamingPdf:Enabled"))
                throw IndependentExportRowSpoolStorage.Denied();
        }
        Check();
        var maxRows=configuration.GetValue("ReportExport:Jobs:StreamingPdf:MaxRowsPerChunk",200);
        var maxSummaries=configuration.GetValue("ReportExport:Jobs:StreamingPdf:MaxSummariesPerChunk",32);
        var maxBytes=configuration.GetValue("ReportExport:Jobs:StreamingPdf:MaxDocumentBytes",4_000_000);
        var maxChunks=configuration.GetValue("ReportExport:Jobs:StreamingPdf:MaxChunks",4096);
        if(snapshot==null||snapshot.Report.ReportGuid==Guid.Empty||snapshot.Datasets.Count is <1 or >IndependentExpressionExportPresentation.MaxSections||
            snapshot.Datasets.Count(d=>!d.Dataset.Calculated) is <1 or >8||sink==null||
            maxRows is <1 or >2000||maxSummaries is <1 or >128||maxBytes is <1024 or >16_000_000||
            maxChunks is <1 or >65536)throw IndependentExportRowSpoolStorage.Denied();
        var print=snapshot.Report.Layout?.PrintSettings;
        if(print!=null)print=IndependentPrintSettingsContract.Resolve(print).Settings;
        var tables=snapshot.Report.Layout?.Tables??Array.Empty<IndependentTableDesign>();
        if(tables.Count>8||tables.Any(t=>t==null||t.Table==null)||
            tables.Select(t=>t.Table.DatasetGuid).Distinct().Count()!=tables.Count||
            tables.Any(t=>!snapshot.Datasets.Any(d=>d.Dataset.DatasetGuid==t.Table.DatasetGuid)))
            throw IndependentExportRowSpoolStorage.Denied();
        var plans=new List<Plan>();
        var ids=new HashSet<Guid>();
        foreach(var data in snapshot.Datasets)
        {
            Check();
            var d=data.Dataset;
            if(d.DatasetGuid==Guid.Empty||!ids.Add(d.DatasetGuid)||d.Columns.Count is <1 or >64||
                data.Rows.Columns!=d.Columns.Count||d.Columns.Where((col,i)=>col.Ordinal!=i+1).Any())
                throw IndependentExportRowSpoolStorage.Denied();
            var table=tables.SingleOrDefault(t=>t.Table.DatasetGuid==d.DatasetGuid);
            if(d.Calculated&&table!=null)throw IndependentExportRowSpoolStorage.Denied();
            IndependentExpressionExportPresentation.ValidateRules(d.ToneRules,d.Columns.Count);
            var schema=new IndependentDatasetSchema(d.DatasetGuid,d.Columns);
            var h=table==null?null:ReportTableLayoutContract.Compile(table.Table,schema);
            string[] labels=Array.Empty<string>();
            if(table?.Footer is { } footer)
            {
                if(footer.Scope=="group")
                {
                    if(table.Grouping==null||footer.GroupGuid!=table.Grouping.GroupingGuid)
                        throw IndependentExportRowSpoolStorage.Denied();
                    var grouping=ReportTableGroupingContract.Freeze(h!.Layout,schema,table.Grouping);
                    labels=grouping.KeyColumnGuids.Select(k=>h.HeaderCells.Single(c=>c.ColumnGuid==k).Label).ToArray();
                }
                else if(table.Grouping!=null)throw IndependentExportRowSpoolStorage.Denied();
                _=ReportTableFooterContract.Evaluate(h!.Layout,schema,footer,
                    new TableFooterSnapshot(d.DatasetGuid,footer.Scope,footer.GroupGuid,true,Array.Empty<IReadOnlyList<string?>>()));
            }
            else if(table?.Grouping!=null)throw IndependentExportRowSpoolStorage.Denied();
            var ordinals=h==null?Enumerable.Range(0,d.Columns.Count).ToArray():
                h.Layout.Columns.Select(c=>c.Field.Ordinal-1).ToArray();
            var columns=h==null?d.Columns.Select(_=>new IndependentPdfColumn(120,"start")).ToArray():
                h.Layout.Columns.Select(c=>new IndependentPdfColumn(c.Width,c.Alignment)).ToArray();
            var headers=h==null?d.Columns.Select((c,i)=>new IndependentPdfCell(0,i,1,1,c.Label)).ToArray():
                h.HeaderCells.Select(c=>new IndependentPdfCell(c.Row,c.Column,c.RowSpan,c.ColSpan,c.Label)).ToArray();
            var shape=new IndependentPdfDataset(d.Label,Array.AsReadOnly(columns),h?.HeaderRows??1,Array.AsReadOnly(headers),
                h?.Layout.RepeatHeader??true,Array.Empty<IReadOnlyList<string?>>(),null,(int)Math.Min(100L,data.Rows.Rows)){ToneRules=d.ToneRules};
            plans.Add(new(data,table,shape,ordinals,labels));
        }

        long emitted=0;
        IndependentPdfDocument Document(IndependentPdfDataset d)
            =>new(snapshot.Report.Name,Array.AsReadOnly(new[]{d})){PrintSettings=print};
        async ValueTask Emit(IndependentPdfDataset d,CancellationToken token)
        {
            Check();token.ThrowIfCancellationRequested();
            if(emitted>=maxChunks)throw IndependentExportRowSpoolStorage.Denied();
            var doc=Document(d);
            if(JsonSerializer.SerializeToUtf8Bytes(doc,Json).Length>maxBytes)
                throw IndependentExportRowSpoolStorage.Denied();
            await sink(doc,token);
            emitted++;
            Check();token.ThrowIfCancellationRequested();
        }
        foreach(var p in plans)
        {
            Check();
            var total=p.Data.Rows.Rows;
            var shape=p.Shape;
            var rows=new List<IReadOnlyList<string?>>();
            // Conservative metadata reservation uses longest possible row-range numbers.
            var rowBase=JsonSerializer.SerializeToUtf8Bytes(Document(shape with{
                Chunk=new(total,long.MaxValue,long.MaxValue,false)}),Json).Length;
            long charge=rowBase;
            long seen=0;
            async ValueTask FlushRows(CancellationToken token)
            {
                if(rows.Count==0)return;
                await Emit(shape with{Rows=Array.AsReadOnly(rows.ToArray()),
                    Chunk=new(total,seen-rows.Count+1,seen,false)},token);
                rows.Clear();charge=rowBase;
            }
            var delivered=await p.Data.Rows.Replay(async(row,token)=>{
                Check();token.ThrowIfCancellationRequested();
                if(seen>=total)throw IndependentExportRowSpoolStorage.Denied();
                var projected=Array.AsReadOnly(p.Ordinals.Select(n=>row[n]).ToArray());
                var size=JsonSerializer.SerializeToUtf8Bytes(projected,Json).LongLength+1;
                if(size>maxBytes-rowBase)throw IndependentExportRowSpoolStorage.Denied();
                if(rows.Count>=maxRows||size>maxBytes-charge)await FlushRows(token);
                rows.Add(projected);charge+=size;seen++;
            },ct);
            if(delivered!=total||seen!=total)throw IndependentExportRowSpoolStorage.Denied();
            await FlushRows(ct);
            if(total==0)await Emit(shape with{Chunk=new(total,0,0,false)},ct);
            if(p.Table?.Footer is not { } footer)continue;

            var summaries=new List<IndependentPdfSummary>();
            var summaryShape=shape with{Chunk=new(total,0,0,true),
                Footer=new(footer.Scope,footer.Rows.Count,Array.Empty<IndependentPdfSummary>())};
            var summaryBase=JsonSerializer.SerializeToUtf8Bytes(Document(summaryShape),Json).Length;
            long summaryCharge=summaryBase;
            async ValueTask FlushSummaries(CancellationToken token,bool force=false)
            {
                if(summaries.Count==0&&!force)return;
                await Emit(summaryShape with{Footer=summaryShape.Footer! with{Summaries=Array.AsReadOnly(summaries.ToArray())}},token);
                summaries.Clear();summaryCharge=summaryBase;
            }
            async ValueTask AddSummary(long count,IReadOnlyList<IndependentPdfKey> keys,IReadOnlyList<TableFooterValue> cells,CancellationToken token)
            {
                if(count<0||count>total)throw IndependentExportRowSpoolStorage.Denied();
                var item=new IndependentPdfSummary(count,keys,Array.AsReadOnly(cells.Select(c=>
                    new IndependentPdfCell(c.Row,c.Column,1,c.ColSpan,c.Value)).ToArray()));
                var size=JsonSerializer.SerializeToUtf8Bytes(item,Json).LongLength+1;
                if(size>maxBytes-summaryBase)throw IndependentExportRowSpoolStorage.Denied();
                if(summaries.Count>=maxSummaries||size>maxBytes-summaryCharge)await FlushSummaries(token);
                summaries.Add(item);summaryCharge+=size;
            }
            if(footer.Scope=="group")
            {
                long covered=0;
                var count=await groups.Evaluate(p.Data,p.Table,async(g,token)=>{
                    if(g.RowCount<=0||g.Key.Count!=p.KeyLabels.Length)throw IndependentExportRowSpoolStorage.Denied();
                    covered=checked(covered+g.RowCount);
                    await AddSummary(g.RowCount,Array.AsReadOnly(p.KeyLabels.Select((label,i)=>
                        new IndependentPdfKey(label,g.Key[i])).ToArray()),g.Cells,token);
                },ct);
                if(covered!=total)throw IndependentExportRowSpoolStorage.Denied();
                await FlushSummaries(ct,count==0);
            }
            else
            {
                var result=await p.Data.EvaluateFooter(p.Table,ct);
                await AddSummary(footer.Scope=="dataset"?total:shape.PreviewSampleRowCount,
                    Array.Empty<IndependentPdfKey>(),result.Cells,ct);
                await FlushSummaries(ct);
            }
        }
        Check();
        return emitted;
    }
}
