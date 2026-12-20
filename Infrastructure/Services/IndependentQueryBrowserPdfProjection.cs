using System.Globalization;
using Application.Core.Report_core.Queries;

namespace Infrastructure.Services;

// A bounded set of ordinary PDF-renderer inputs. The server never launches a
// browser for this route, and sends neither SQL, source identities nor preview-only data.
public sealed record IndependentQueryBrowserPdfSection(ExportPdfData Data,bool ChartOnly=false);
public sealed record IndependentQueryBrowserPdfData(Guid ReportGuid,Guid? RevisionGuid,string Title,
    IReadOnlyList<IndependentQueryBrowserPdfSection> Sections,IndependentPrintSettings? PrintSettings,ReportPrintFontPreview? PrintFont);
public sealed class IndependentQueryPdfLimitException:Exception
{
    public const string PublicMessage="حجم گزارش برای PDF بیش از حد مجاز است؛ فیلترها را محدود کنید یا خروجی Excel بگیرید.";
    public IndependentQueryPdfLimitException():base(PublicMessage){}
}

public sealed class IndependentQueryBrowserPdfProjection(string title)
{
    private readonly List<IndependentQueryBrowserPdfSection> sections=new();
    private long chars,cells,rows;
    private List<string[]>? continuation;
    private string? previousLabel;
    private string[]? previousHeaders;
    private long previousEnd,previousTotal;

    private void Charge(string value)
    {
        chars+=value.Length;
        if(value.Length>1024||chars>ReportExportService.BrowserPdfMaxCharacters)throw new IndependentQueryPdfLimitException();
    }

    private void NewSection(ExportPdfData data,bool chartOnly=false)
    {
        if(sections.Count>=100)throw new IndependentQueryPdfLimitException();
        foreach(var header in data.Headers)Charge(header);
        Charge(data.Title);
        sections.Add(new(data,chartOnly));
    }

    private void AddRows(List<string[]> destination,IEnumerable<IReadOnlyList<string?>> values,int width)
    {
        var limit=ReportExportService.RowLimit("pdf",width);
        foreach(var row in values)
        {
            if(row.Count!=width)throw IndependentExportRowSpoolStorage.Denied();
            if(destination.Count>=limit||++rows>ReportExportService.BrowserPdfMaxRows||(cells+=width)>ReportExportService.BrowserPdfMaxCells)throw new IndependentQueryPdfLimitException();
            var projected=row.Select(v=>v??"").ToArray();
            foreach(var value in projected)Charge(value);
            destination.Add(projected);
        }
    }

    private void EndContinuation(){continuation=null;previousLabel=null;previousHeaders=null;previousEnd=previousTotal=0;}

    private void Dataset(IndependentPdfDataset dataset,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var width=dataset.Columns.Count;
        if(width is <1 or >500)throw IndependentExportRowSpoolStorage.Denied();
        // Keep all user-defined hierarchy labels in the ordinary PDF heading.
        var headers=Enumerable.Range(0,width).Select(i=>string.Join("\n",dataset.Headers
            .Where(h=>h.Column<=i&&i<h.Column+h.ColSpan).OrderBy(h=>h.Row)
            .Select(h=>h.Text??"").Where(t=>t.Length>0))).ToArray();
        if(dataset.Chunk?.SummaryOnly!=true)
        {
            var part=dataset.Chunk;
            if(continuation==null||part==null||part.FirstRow<=1||
                previousLabel!=dataset.Label||previousEnd+1!=part.FirstRow||previousTotal!=part.DatasetRows||
                !previousHeaders!.SequenceEqual(headers))
            {
                continuation=new();
                var caption=sections.Count==0&&part!=null&&dataset.Footer==null?title:title+" — "+dataset.Label;
                NewSection(new(caption,headers,continuation));
            }
            AddRows(continuation,dataset.Rows,width);
            previousHeaders=headers;previousLabel=dataset.Label;
            previousEnd=part?.LastRow??0;previousTotal=part?.DatasetRows??0;
        }
        if(dataset.Footer is not {} footer)return;
        EndContinuation();
        var summaryHeaders=new[]{"گروه / محدوده","تعداد ردیف مبنا"}.Concat(headers).ToArray();
        var summaryRows=new List<string[]>();
        NewSection(new(title+" — خلاصه "+dataset.Label,summaryHeaders,summaryRows));
        foreach(var summary in footer.Summaries)
        {
            ct.ThrowIfCancellationRequested();
            var group=summary.Keys.Count>0?string.Join(" / ",summary.Keys.Select(k=>k.Label+": "+(k.Value??"—"))):
                footer.Scope=="visibleRows"?"نمونه":"جمع";
            for(var r=0;r<footer.Rows;r++)
            {
                var values=new string?[width+2];values[0]=group;values[1]=summary.RowCount.ToString(CultureInfo.InvariantCulture);
                foreach(var cell in summary.Cells.Where(c=>c.Row==r))values[cell.Column+2]=cell.Text;
                AddRows(summaryRows,new[]{values},summaryHeaders.Length);
            }
        }
    }

    private void Chart(IndependentPdfChart chart)
    {
        EndContinuation();
        var labels=chart.Labels.ToArray();
        foreach(var label in labels)Charge(label);
        var series=chart.Series.Select(s=>{
            Charge(s.Label);
            if(s.Values.Count!=labels.Length)throw IndependentExportRowSpoolStorage.Denied();
            return new ChartSeries(s.Label,s.Values.Select(v=>{
                if(v==null)return (double?)null;
                if(!double.TryParse(v,NumberStyles.Float,CultureInfo.InvariantCulture,out var number)||!double.IsFinite(number))
                    throw IndependentExportRowSpoolStorage.Denied();
                return (double?)number;
            }).ToArray());
        }).ToArray();
        var name=chart.Title+" | تعداد ردیف مبنا: "+chart.SourceRows.ToString(CultureInfo.InvariantCulture)+
            (chart.Partial?" | نمایش بخشی از دسته‌ها":"");
        var definition=new ChartDefinition(Guid.NewGuid(),name,chart.Mode=="stacked"?"stacked":"bar",null,new(),true,true);
        NewSection(new(title,new[]{"نمودار"},Array.Empty<string[]>()){Charts=new[]{new ChartData(definition,labels,series,null)}},true);
        // Keep exact values even where plotted geometry uses floating point.
        var headers=new[]{"گروه"}.Concat(chart.Series.Select(s=>s.Label)).ToArray();
        var matrix=new List<string[]>();
        NewSection(new(title+" — داده نمودار",headers,matrix));
        AddRows(matrix,labels.Select((label,i)=>new string?[]{label}.Concat(chart.Series.Select(s=>s.Values[i])).ToArray()),headers.Length);
    }

    public void Add(IndependentPdfDocument document,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(document.SampleOnly)throw IndependentExportRowSpoolStorage.Denied();
        if(document.Flow==null)
        {
            foreach(var dataset in document.Datasets)Dataset(dataset,ct);
            return;
        }
        foreach(var block in document.Flow)
        {
            ct.ThrowIfCancellationRequested();
            switch(block.Kind)
            {
                case "data":
                    foreach(var index in block.DatasetIndices??throw IndependentExportRowSpoolStorage.Denied())
                        Dataset(document.Datasets[index],ct);
                    break;
                case "chart":Chart(block.Chart??throw IndependentExportRowSpoolStorage.Denied());break;
                case "text":case "signature":
                    EndContinuation();
                    var label=block.Kind=="signature"?"امضا":"متن";
                    var textRows=new List<string[]>();
                    NewSection(new(title,new[]{label},textRows));
                    AddRows(textRows,new[]{new string?[]{block.Text??""}},1);
                    break;
                // The ordinary renderer starts each section on a fresh page;
                // visual-only separators do not represent report records.
                case "divider":case "spacer":case "pageBreak":EndContinuation();break;
                default:throw IndependentExportRowSpoolStorage.Denied();
            }
        }
    }

    public IndependentQueryBrowserPdfData Complete(Guid reportGuid,Guid? revision,
        IndependentPrintSettings? settings,ReportPrintFontPreview? font)
    {
        if(sections.Count==0)throw IndependentExportRowSpoolStorage.Denied();
        EndContinuation();
        return new(reportGuid,revision,title,sections.AsReadOnly(),settings,font);
    }
}
