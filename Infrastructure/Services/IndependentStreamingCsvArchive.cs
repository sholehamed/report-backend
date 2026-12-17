using System.Globalization;
using System.IO.Compression;
using System.Text;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Writes only to a caller-owned private, discardable stream. The caller must
// not publish any bytes until Render has returned successfully and authorization
// has been revalidated. No public endpoint or worker activation in this phase.
public sealed class IndependentStreamingCsvArchive(IndependentExternalGroupEvaluator groups,IConfiguration configuration)
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static string Number(long n)=>n.ToString(CultureInfo.InvariantCulture);
    private sealed record Plan(IndependentSpooledDataset Data,IndependentTableDesign? Table,
        CompiledTableLayout? Header,int[] Ordinals,string[] Labels);

    public async Task Render(IndependentSpooledReport snapshot,Stream destination,CancellationToken ct=default)
    {
        IndependentVisualTabularProjection? visual=null;
        void RequireEnabled()
        {
            if(!configuration.GetValue<bool>("ReportExport:Jobs:StreamingCsv:Enabled"))
                throw IndependentExportRowSpoolStorage.Denied();
            visual?.Check();
        }
        RequireEnabled();ct.ThrowIfCancellationRequested();
        var max=configuration.GetValue("ReportExport:Jobs:StreamingCsv:MaxUncompressedBytes",4_000_000_000L);
        if(snapshot==null||snapshot.Report.ReportGuid==Guid.Empty||snapshot.Datasets.Count is <1 or >IndependentExpressionExportPresentation.MaxSections||
            snapshot.Datasets.Count(d=>!d.Dataset.Calculated) is <1 or >8||
            destination==null||!destination.CanWrite||!destination.CanSeek||destination.Position!=0||destination.Length!=0||
            max<1||max>1_000_000_000_000L)throw IndependentExportRowSpoolStorage.Denied();
        var tables=snapshot.Report.Layout?.Tables??Array.Empty<IndependentTableDesign>();
        if(tables.Count>8||tables.Any(t=>t==null||t.Table==null)||
            tables.Select(t=>t.Table.DatasetGuid).Distinct().Count()!=tables.Count||
            tables.Any(t=>!snapshot.Datasets.Any(d=>d.Dataset.DatasetGuid==t.Table.DatasetGuid)))
            throw IndependentExportRowSpoolStorage.Denied();
        var ids=new HashSet<Guid>();
        var plans=new List<Plan>();
        foreach(var data in snapshot.Datasets)
        {
            var d=data.Dataset;
            if(d.DatasetGuid==Guid.Empty||!ids.Add(d.DatasetGuid)||d.Columns.Count is <1 or >64||
                data.Rows.Columns!=d.Columns.Count||d.Columns.Where((col,i)=>col.Ordinal!=i+1).Any())
                throw IndependentExportRowSpoolStorage.Denied();
            var table=tables.SingleOrDefault(t=>t.Table.DatasetGuid==d.DatasetGuid);
            if(d.Calculated&&table!=null)throw IndependentExportRowSpoolStorage.Denied();
            IndependentExpressionExportPresentation.ValidateRules(d.ToneRules,d.Columns.Count);
            var schema=new IndependentDatasetSchema(d.DatasetGuid,d.Columns);
            var header=table==null?null:ReportTableLayoutContract.Compile(table.Table,schema);
            if(table?.Footer is { } footer)
            {
                if(footer.Scope=="group")
                {
                    if(table.Grouping==null||footer.GroupGuid!=table.Grouping.GroupingGuid)
                        throw IndependentExportRowSpoolStorage.Denied();
                    _=ReportTableGroupingContract.Freeze(header!.Layout,schema,table.Grouping);
                }
                else if(table.Grouping!=null)throw IndependentExportRowSpoolStorage.Denied();
                _=ReportTableFooterContract.Evaluate(header!.Layout,schema,footer,
                    new TableFooterSnapshot(d.DatasetGuid,footer.Scope,footer.GroupGuid,true,Array.Empty<IReadOnlyList<string?>>()));
            }
            else if(table?.Grouping!=null)throw IndependentExportRowSpoolStorage.Denied();
            var ordinals=header==null?Enumerable.Range(0,d.Columns.Count).ToArray():
                header.Layout.Columns.Select(c=>c.Field.Ordinal-1).ToArray();
            var labels=header==null?d.Columns.Select(c=>c.Label).ToArray():
                header.HeaderCells.Where(c=>c.ColumnGuid.HasValue).OrderBy(c=>c.Column).Select(c=>c.Label).ToArray();
            if(labels.Length!=ordinals.Length)throw IndependentExportRowSpoolStorage.Denied();
            plans.Add(new(data,table,header,ordinals,labels));
        }

        visual=new(snapshot,configuration);
        await visual.Prepare(ct);
        var ordered=visual.Ordered().ToArray();
        long bytes=0;
        using(var archive=new ZipArchive(destination,ZipArchiveMode.Create,true))
        {
            async Task Write(string name,Func<Func<IEnumerable<string?>,CancellationToken,ValueTask>,Task> body)
            {
                RequireEnabled();ct.ThrowIfCancellationRequested();
                await using var stream=archive.CreateEntry(name,CompressionLevel.Fastest).Open();
                async ValueTask Put(byte[] data,CancellationToken token)
                {
                    RequireEnabled();ct.ThrowIfCancellationRequested();token.ThrowIfCancellationRequested();
                    if(data.LongLength>max-bytes)throw IndependentExportRowSpoolStorage.Denied();
                    await stream.WriteAsync(data.AsMemory(),token);
                    bytes+=data.LongLength;
                }
                await Put(new byte[]{0xef,0xbb,0xbf},ct);
                await body((row,token)=>Put(Utf8.GetBytes(string.Join(",",row.Select(IndependentReportCsvArchive.Quote))+"\r\n"),token));
            }

            var index=new List<string?[]>();
            for(var i=0;i<ordered.Length;i++)
            {
                var entry=ordered[i];
                var prefix=(entry.Block==null?"dataset-":"block-")+(i+1).ToString("D3",CultureInfo.InvariantCulture);
                if(entry.Data==null)
                {
                    var matrix=visual.Materialize(entry.Block!,ct);
                    await Write(prefix+".csv",async write=>{
                        foreach(var row in matrix.Rows)await write(row,ct);
                    });
                    index.Add(new[]{snapshot.Report.Name,matrix.Label,prefix+".csv",null,
                        Number(matrix.Rows.Count-matrix.HeaderRows),"0","",Number(matrix.HeaderRows)});
                    continue;
                }
                var p=plans.Single(plan=>plan.Data==entry.Data);
                var width=p.Ordinals.Length;
                var count=p.Data.Rows.Rows;
                var preview=Math.Min(100L,count);
                await Write(prefix+".csv",async write=>{
                    if(p.Header==null)await write(p.Labels,ct);
                    else
                    {
                        var grid=new string?[p.Header.HeaderRows][];
                        for(var r=0;r<grid.Length;r++)grid[r]=new string?[width];
                        foreach(var cell in p.Header.HeaderCells)grid[cell.Row][cell.Column]=cell.Label;
                        foreach(var row in grid)await write(row,ct);
                    }
                    var delivered=await p.Data.Rows.Replay(async(row,token)=>{
                        await write(p.Ordinals.Select(n=>row[n]),token);
                    },ct);
                    if(delivered!=count)throw IndependentExportRowSpoolStorage.Denied();
                });
                string? summary=null;
                var footer=p.Table?.Footer;
                if(footer!=null)
                {
                    summary=prefix+"-summary.csv";
                    await Write(summary,async write=>{
                        string?[] FooterRow(IReadOnlyList<TableFooterValue> cells,int r)
                        {
                            var row=new string?[width];
                            foreach(var c in cells.Where(c=>c.Row==r))
                            {
                                if(c.Column<0||c.Column>=width||c.ColSpan<1||c.ColSpan>width-c.Column)
                                    throw IndependentExportRowSpoolStorage.Denied();
                                row[c.Column]=c.Value;
                            }
                            return row;
                        }
                        if(footer.Scope=="group")
                        {
                            var keys=p.Table!.Grouping!.KeyColumnGuids;
                            var labels=keys.Select(k=>p.Labels[Array.FindIndex(p.Header!.Layout.Columns.ToArray(),c=>c.ColumnGuid==k)]);
                            await write(labels.SelectMany(l=>new[]{"کلید: "+l,"نوع کلید"})
                                .Concat(new[]{"تعداد ردیف گروه","ردیف پابرگ"}).Concat(p.Labels),ct);
                            long covered=0;
                            await groups.Evaluate(p.Data,p.Table,async(group,token)=>{
                                if(group.Key.Count!=keys.Count)throw IndependentExportRowSpoolStorage.Denied();
                                covered=checked(covered+group.RowCount);
                                var fields=group.Key.SelectMany(v=>new string?[]{v,v==null?"NULL":"value"}).ToArray();
                                for(var r=0;r<footer.Rows.Count;r++)
                                    await write(fields.Concat(new[]{Number(group.RowCount),Number(r+1)}).Concat(FooterRow(group.Cells,r)),token);
                            },ct);
                            if(covered!=count)throw IndependentExportRowSpoolStorage.Denied();
                        }
                        else
                        {
                            var result=await p.Data.EvaluateFooter(p.Table!,ct);
                            await write(new[]{"محدوده محاسبه","تعداد ردیف مبنا","ردیف پابرگ"}.Concat(p.Labels),ct);
                            for(var r=0;r<footer.Rows.Count;r++)
                                await write(new[]{IndependentReportCsvArchive.ScopeLabel(footer.Scope),
                                    Number(footer.Scope=="dataset"?count:preview),Number(r+1)}.Concat(FooterRow(result.Cells,r)),ct);
                        }
                    });
                }
                index.Add(new[]{snapshot.Report.Name,p.Data.Dataset.Label,prefix+".csv",summary,Number(count),
                    Number(preview),IndependentReportCsvArchive.ScopeLabel(footer?.Scope),Number(p.Header?.HeaderRows??1)});
            }
            await Write("report-index.csv",async write=>{
                await write(new[]{"گزارش","مجموعه داده","فایل داده","فایل خلاصه","تعداد ردیف خروجی","تعداد ردیف نمونه","محدوده پابرگ","تعداد ردیف سربرگ"},ct);
                foreach(var row in index)await write(row,ct);
            });
        }
        RequireEnabled();ct.ThrowIfCancellationRequested();
        // ZIP metadata/deflate overhead may exceed the uncompressed payload.
        // The caller-owned artifact stage must independently enforce its byte quota.
        await destination.FlushAsync(ct);
        ct.ThrowIfCancellationRequested();
        destination.Position=0;
    }
}
