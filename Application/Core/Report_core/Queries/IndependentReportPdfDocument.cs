using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// PDF-specific presentation DTO: no source identities, SQL metadata, GUIDs or runtime inputs.
// Internal printable model for server-side HTML and headless Chromium.
// Rendering does not evaluate totals or authorize any rows. No public raw-data endpoint.
public sealed record IndependentPdfColumn(int Width,string Alignment);
public sealed record IndependentPdfCell(int Row,int Column,int RowSpan,int ColSpan,string? Text);
public sealed record IndependentPdfKey(string Label,string? Value);
public sealed record IndependentPdfSummary(long RowCount,IReadOnlyList<IndependentPdfKey> Keys,
    IReadOnlyList<IndependentPdfCell> Cells);
public sealed record IndependentPdfFooter(string Scope,int Rows,IReadOnlyList<IndependentPdfSummary> Summaries);
public sealed record IndependentPdfDataset(string Label,IReadOnlyList<IndependentPdfColumn> Columns,
    int HeaderRows,IReadOnlyList<IndependentPdfCell> Headers,bool RepeatHeader,
    IReadOnlyList<IReadOnlyList<string?>> Rows,IndependentPdfFooter? Footer,int PreviewSampleRowCount)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IndependentPdfChunkInfo? Chunk {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IndependentExpressionToneRule>? ToneRules{get;init;}
}
// Streaming-only metadata; row ranges are one-based, or zero for empty/summary chunks.
public sealed record IndependentPdfChunkInfo(long DatasetRows,long FirstRow,long LastRow,bool SummaryOnly);
public sealed record IndependentPdfChartSeries(string Label,IReadOnlyList<string?> Values);
public sealed record IndependentPdfChart(string Title,string Mode,long SourceRows,bool Partial,
    IReadOnlyList<string> Labels,IReadOnlyList<IndependentPdfChartSeries> Series);
public sealed record IndependentPdfFlowBlock(string Kind,string? Text=null,string? TextStyle=null,
    string? Alignment=null,int? HeightMm=null,IReadOnlyList<int>? DatasetIndices=null,IndependentPdfChart? Chart=null);
public sealed record IndependentPdfDocument(string Title,IReadOnlyList<IndependentPdfDataset> Datasets)
{
    public IndependentPrintSettings? PrintSettings {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IndependentPdfFlowBlock>? Flow{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SampleOnly{get;init;}
}

public static class IndependentReportPdfDocument
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("ساخت سند PDF گزارش امکان‌پذیر نیست یا از محدودیت مجاز عبور کرده است.");

    public static IndependentPdfDocument Build(IndependentExportSnapshot snapshot,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(snapshot==null||snapshot.ReportGuid==Guid.Empty||snapshot.Datasets==null||
            snapshot.Datasets.Count is <1 or >IndependentExpressionExportPresentation.MaxSections||
            snapshot.Datasets.Count(d=>!d.Calculated) is <1 or >8)throw Denied();
        var result=new List<IndependentPdfDataset>();
        var totalRows=0;
        long bodyCells=0,summaryCells=0;
        foreach(var d in snapshot.Datasets)
        {
            ct.ThrowIfCancellationRequested();
            var width=d.Columns.Count;
            if(width is <1 or >64||d.Rows.Count>10_000||
                d.PreviewSampleRowCount!=Math.Min(100,d.Rows.Count))throw Denied();
            totalRows+=d.Rows.Count;
            bodyCells+=(long)d.Rows.Count*width;
            if(totalRows>20_000||bodyCells>500_000)throw Denied();
            var t=d.Table;var h=t?.Header;
            if(d.Calculated&&t!=null)throw Denied();
            IndependentExpressionExportPresentation.ValidateRules(d.ToneRules,width);
            if(h!=null&&(h.Layout.DatasetGuid!=d.DatasetGuid||
                !h.Layout.Columns.Select(c=>c.Field.Ordinal).SequenceEqual(d.Columns.Select(c=>c.Ordinal))))throw Denied();
            var columns=h==null?d.Columns.Select(_=>new IndependentPdfColumn(120,"start")).ToArray():
                h.Layout.Columns.Select(c=>new IndependentPdfColumn(c.Width,c.Alignment)).ToArray();
            if(columns.Any(c=>c.Width is <24 or >1200||c.Alignment is not ("start" or "center" or "end")))throw Denied();
            var headerRows=h?.HeaderRows??1;
            var headers=h==null?d.Columns.Select((c,i)=>new IndependentPdfCell(0,i,1,1,c.Label)).ToArray():
                h.HeaderCells.Select(c=>new IndependentPdfCell(c.Row,c.Column,c.RowSpan,c.ColSpan,c.Label)).ToArray();
            ValidateGrid(headers,headerRows,width);
            var rows=new List<IReadOnlyList<string?>>(d.Rows.Count);
            foreach(var row in d.Rows)
            {
                ct.ThrowIfCancellationRequested();
                if(row.Count!=width)throw Denied();
                rows.Add(Array.AsReadOnly(row.ToArray()));
            }
            IndependentPdfFooter? footer=null;
            if(t?.Footer is { } f)
            {
                var footerRows=f.Rows.Count;
                if(footerRows is <1 or >8)throw Denied();
                var summaries=new List<IndependentPdfSummary>();
                void Add(int rowCount,IReadOnlyList<IndependentPdfKey> keys,IReadOnlyList<TableFooterValue> cells)
                {
                    ct.ThrowIfCancellationRequested();
                    if(rowCount<0||rowCount>d.Rows.Count)throw Denied();
                    summaryCells+=cells.Count;
                    if(summaryCells>16_384)throw Denied();
                    var printable=cells.Select(c=>new IndependentPdfCell(c.Row,c.Column,1,c.ColSpan,c.Value)).ToArray();
                    ValidateGrid(printable,footerRows,width);
                    summaries.Add(new(rowCount,keys,Array.AsReadOnly(printable)));
                }
                if(f.Scope=="group")
                {
                    var keys=t.Grouping?.KeyColumnGuids??throw Denied();
                    if(keys.Count is <1 or >4||t.Groups.Count>256||t.Cells.Count!=0)throw Denied();
                    var labels=keys.Select(k=>h!.HeaderCells.Single(c=>c.ColumnGuid==k).Label).ToArray();
                    if(t.Groups.Sum(g=>(long)g.RowCount)!=d.Rows.Count)throw Denied();
                    foreach(var g in t.Groups)
                    {
                        if(g.RowCount<=0||g.Key.Count!=labels.Length)throw Denied();
                        Add(g.RowCount,Array.AsReadOnly(labels.Select((label,i)=>new IndependentPdfKey(label,g.Key[i])).ToArray()),g.Cells);
                    }
                }
                else if(f.Scope is "dataset" or "visibleRows")
                {
                    if(t.Groups.Count!=0||t.Grouping!=null)throw Denied();
                    Add(f.Scope=="dataset"?d.Rows.Count:d.PreviewSampleRowCount,Array.Empty<IndependentPdfKey>(),t.Cells);
                }
                else throw Denied();
                footer=new(f.Scope,footerRows,summaries.AsReadOnly());
            }
            result.Add(new(d.Label,Array.AsReadOnly(columns),headerRows,Array.AsReadOnly(headers),
                h?.Layout.RepeatHeader??true,rows.AsReadOnly(),footer,d.PreviewSampleRowCount){ToneRules=d.ToneRules});
        }
        var document=new IndependentPdfDocument(snapshot.Name,result.AsReadOnly()){
            PrintSettings=snapshot.PrintSettings==null?null:IndependentPrintSettingsContract.Resolve(snapshot.PrintSettings).Settings};
        // Preserve the existing buffered-document budget until the streaming/spool path replaces it.
        if(JsonSerializer.SerializeToUtf8Bytes(document,Json).Length>24_000_000)throw Denied();
        ct.ThrowIfCancellationRequested();
        return document;
    }

    private static void ValidateGrid(IReadOnlyList<IndependentPdfCell> cells,int rows,int width)
    {
        if(rows is <1 or >8||cells.Count<1||cells.Count>rows*width)throw Denied();
        var occupied=new bool[rows,width];
        foreach(var c in cells)
        {
            if(c.Row<0||c.Row>=rows||c.Column<0||c.Column>=width||
                c.RowSpan<1||c.RowSpan>rows-c.Row||c.ColSpan<1||c.ColSpan>width-c.Column)throw Denied();
            for(var r=c.Row;r<c.Row+c.RowSpan;r++)
                for(var col=c.Column;col<c.Column+c.ColSpan;col++)
                {
                    if(occupied[r,col])throw Denied();
                    occupied[r,col]=true;
                }
        }
        foreach(var value in occupied)if(!value)throw Denied();
    }
}
