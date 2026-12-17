using System.Globalization;
using System.Net;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Server-owned HTML; no script, remote resource, SQL or client-supplied markup.
// A future isolated Chromium worker prints this document. TextWriter permits
// writing to a private spool without retaining an additional HTML string.
public static class IndependentReportPrintHtml
{
    private static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    private static ServiceExeption Denied()=>new("ساخت سند چاپی گزارش امکان‌پذیر نیست.");

    public static void Write(IndependentPdfDocument document,TextWriter output,CancellationToken ct=default,IndependentPrintFont? font=null)
    {
        ct.ThrowIfCancellationRequested();
        if(document==null||output==null||document.Datasets==null||(document.Datasets.Count==0&&document.Flow==null))throw Denied();
        var page=IndependentPrintSettingsContract.Resolve(document.PrintSettings);
        var pageWidthPixels=page.PrintableWidthPixels;
        if(document.PrintSettings?.Font!=null&&font==null)throw Denied();
        void W(string value)=>output.Write(value);
        void T(string? value)=>W(WebUtility.HtmlEncode(value??""));
        void Number(long value)=>W(value.ToString(Inv));
        W("""
<!DOCTYPE html>
<html lang="fa" dir="rtl"><head><meta charset="utf-8"/>
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; font-src data:; base-uri 'none'; form-action 'none'"/>
<title>
""");
        T(document.Title);
        W("""
</title><style>
@page {size:A4 landscape;margin:10mm}
* {box-sizing:border-box}
html {direction:rtl;font-family:Vazirmatn,Vazir,Arial,sans-serif;font-size:10pt;color:#172b32}
body {margin:0}
section.band + section.band {break-before:page}
h1 {font-size:15pt;margin:0 0 3mm;overflow-wrap:anywhere}
h2 {font-size:12pt;margin:0 0 2mm;overflow-wrap:anywhere}
h3 {font-size:11pt;margin:4mm 0 2mm;break-after:avoid;overflow-wrap:anywhere}
p {margin:1mm 0 2mm;overflow-wrap:anywhere}
table {border-collapse:collapse;table-layout:fixed;width:100%;direction:rtl}
thead {display:table-header-group}
thead.once {display:table-row-group}
tr {break-inside:avoid}
th,td {border:1px solid #aeb9c1;padding:1.5mm;vertical-align:top;white-space:pre-wrap;overflow-wrap:anywhere;word-break:normal}
th {background:#e1eaf1;text-align:center;print-color-adjust:exact;-webkit-print-color-adjust:exact}
td.start {text-align:start} td.center {text-align:center} td.end {text-align:end}
td.summary {background:#f1f5f7;font-weight:bold;print-color-adjust:exact;-webkit-print-color-adjust:exact}
td.positive {background:#dcfce7;color:#14532d}
td.warning {background:#fef3c7;color:#78350f}
td.negative {background:#fee2e2;color:#7f1d1d}
td.emphasis {background:#dbeafe;color:#1e3a8a}
td.positive,td.warning,td.negative,td.emphasis {print-color-adjust:exact;-webkit-print-color-adjust:exact}
.meta {color:#465560;font-size:9pt}
</style>
""");
        if(document.PrintSettings!=null)
        {
            var settings=page.Settings;var m=settings.Margins;
            W("<style>@page{size:");W(page.WidthMm.ToString(Inv));W("mm ");W(page.HeightMm.ToString(Inv));
            W("mm;margin:");Number(m.TopMm);W("mm ");Number(m.RightMm);W("mm ");
            Number(m.BottomMm);W("mm ");Number(m.LeftMm);W("mm}");
            W("html{font-size:");Number(settings.BodySizePt);W("pt}");
            W("h1{font-size:");Number(settings.TitleSizePt);W("pt}");
            W("thead th{font-size:");Number(settings.HeaderSizePt);W("pt}");
            W("table.totals td{font-size:");Number(settings.FooterSizePt);W("pt}</style>");
        }
        if(font!=null)
        {
            void Face(string format,string bytes,int weight)
            {
                var cssFormat=format switch{"woff2"=>"woff2","ttf"=>"truetype","otf"=>"opentype",_=>throw Denied()};
                W("@font-face{font-family:ReportBundled;src:url(data:font/");W(format);
                W(";base64,");W(bytes);W(") format('");W(cssFormat);
                W("');font-weight:");Number(weight);W(";font-style:normal}");
            }
            W("<style>");Face(font.RegularFormat,font.RegularBase64,400);
            if(font.HasBold)Face(font.BoldFormat,font.BoldBase64,700);
            W("html{font-family:ReportBundled,sans-serif}</style>");
        }
        if(document.Flow!=null)W("<style>section.band + section.band{break-before:auto}.visual-text{white-space:pre-wrap;overflow-wrap:anywhere;margin:2mm 0}.visual-signature span{display:inline-block;min-width:40mm;border-bottom:1px solid;padding-bottom:8mm}.visual-break{break-before:page}.visual-chart{break-inside:avoid;margin:3mm 0}.visual-chart svg{max-height:70mm}section.band{margin:2mm 0}</style>");
        W("</head><body>");
        void WriteDataset(IndependentPdfDataset d)
        {
            ct.ThrowIfCancellationRequested();
            var width=d.Columns.Count;
            if(width==0||d.HeaderRows<1||d.Columns.Any(c=>c.Width<1||
                c.Alignment is not ("start" or "center" or "end")))throw Denied();
            foreach(var row in d.Rows)if(row.Count!=width)throw Denied();
            IndependentExpressionExportPresentation.ValidateRules(d.ToneRules,width);
            // Greedy contiguous horizontal bands: no projected column is discarded.
            // A single extra-wide column is allowed and fitted to the printable page.
            var bands=new List<(int Start,int End)>();
            for(var start=0;start<width;)
            {
                var end=start;var used=0;
                while(end<width)
                {
                    var next=Math.Min(pageWidthPixels,d.Columns[end].Width);
                    if(end>start&&used+next>pageWidthPixels)break;
                    used+=next;end++;
                }
                bands.Add((start,end));start=end;
            }
            for(var b=0;b<bands.Count;b++)
            {
                ct.ThrowIfCancellationRequested();
                var (start,end)=bands[b];
                void ColGroup()
                {
                    W("<colgroup>");
                    var total=Enumerable.Range(start,end-start).Sum(i=>(long)Math.Min(pageWidthPixels,d.Columns[i].Width));
                    for(var c=start;c<end;c++)
                    {
                        W("<col style=\"width:");
                        W((100d*Math.Min(pageWidthPixels,d.Columns[c].Width)/total).ToString("0.######",Inv));
                        W("%\"/>");
                    }
                    W("</colgroup>");
                }
                void Grid(IReadOnlyList<IndependentPdfCell> cells,int rows,bool heading)
                {
                    for(var r=0;r<rows;r++)
                    {
                        ct.ThrowIfCancellationRequested();W("<tr>");
                        foreach(var cell in cells.Where(c=>c.Row==r).OrderBy(c=>c.Column))
                        {
                            var left=Math.Max(start,cell.Column);var right=Math.Min(end,cell.Column+cell.ColSpan);
                            if(left>=right)continue;
                            var tag=heading?"th":"td";
                            W("<"+tag+" rowspan=\"");Number(cell.RowSpan);W("\" colspan=\"");Number(right-left);W("\"");
                            if(!heading)W(" class=\"summary\"");
                            W("><bdi dir=\"auto\">");T(cell.Text);W("</bdi>");
                            // A split merged cell repeats its value with an explicit continuation marker.
                            if(cell.Column<start||cell.Column+cell.ColSpan>end)
                                W("<span class=\"meta\"> (ادامه سلول ادغام‌شده)</span>");
                            W("</"+tag+">");
                        }
                        W("</tr>");
                    }
                }
                W("<section class=\"band\">");
                if(document.Flow==null){W("<h1>");T(document.Title);W("</h1>");}
                W("<h2>");T(d.Label);
                W("</h2><p class=\"meta\">تعداد ردیف خروجی: ");Number(d.Chunk?.DatasetRows??d.Rows.Count);
                if(d.Chunk is { } chunk)
                {
                    if(chunk.SummaryOnly)W(" | خلاصه محاسبات");
                    else if(d.Rows.Count>0)
                    {
                        W(" | ردیف ");Number(chunk.FirstRow);W(" تا ");Number(chunk.LastRow);
                    }
                }
                W(" | بخش ستون‌ها: ");Number(b+1);W(" از ");Number(bands.Count);
                W(" | ستون ");Number(start+1);W(" تا ");Number(end);W("</p><table class=\"data\">");
                ColGroup();
                W(d.RepeatHeader?"<thead>":"<thead class=\"once\">");
                Grid(d.Headers,d.HeaderRows,true);W("</thead><tbody>");
                foreach(var row in d.Rows)
                {
                    ct.ThrowIfCancellationRequested();W("<tr>");
                    for(var c=start;c<end;c++)
                    {
                        W("<td class=\"");W(d.Columns[c].Alignment);
                        var tone=IndependentExpressionExportPresentation.Tone(d.ToneRules,row,c);
                        if(tone!=null){W(" ");W(tone);}
                        W("\"><bdi dir=\"auto\">");T(row[c]);W("</bdi></td>");
                    }
                    W("</tr>");
                }
                if(d.Rows.Count==0&&d.Chunk?.SummaryOnly!=true)
                {
                    W("<tr><td colspan=\"");Number(end-start);W("\">هیچ رکوردی مطابق فیلترها یافت نشد.</td></tr>");
                }
                W("</tbody></table>");
                if(d.Footer is { } footer)
                {
                    W("<h3>");
                    T(footer.Scope switch{
                        "dataset"=>"کل داده مجاز",
                        "visibleRows"=>"فقط نمونه پیش‌نمایش (نه کل خروجی)",
                        "group"=>"گروه‌های کل داده مجاز",
                        _=>throw Denied()
                    });
                    W("</h3>");
                    if(footer.Summaries.Count==0)W("<p>گروهی برای این مجموعه داده وجود ندارد.</p>");
                    foreach(var summary in footer.Summaries)
                    {
                        ct.ThrowIfCancellationRequested();
                        W("<p class=\"meta\">تعداد ردیف مبنا: ");Number(summary.RowCount);W("</p>");
                        foreach(var key in summary.Keys)
                        {
                            W("<p><bdi dir=\"auto\">");T(key.Label);W("</bdi>: <bdi dir=\"auto\">");
                            T(key.Value==null?"NULL":key.Value==""?"(متن خالی)":key.Value);W("</bdi></p>");
                        }
                        W("<table class=\"totals\">");ColGroup();W("<tbody>");
                        Grid(summary.Cells,footer.Rows,false);W("</tbody></table>");
                    }
                }
                W("</section>");
            }
        }
        if(document.Flow==null)
            foreach(var d in document.Datasets)WriteDataset(d);
        else
        {
            if(document.Flow.Count is <1 or >64)throw Denied();
            if(document.SampleOnly)W("<p class=\"meta\">پیش‌نمایش چاپ — نمونه داده</p>");
            foreach(var b in document.Flow)
            {
                ct.ThrowIfCancellationRequested();
                switch(b.Kind)
                {
                    case "text":case "signature":
                        if(b.Alignment is not ("start" or "center" or "end")||b.TextStyle is not ("title" or "body")||b.Text==null)throw Denied();
                        var tag=b.TextStyle=="title"?"h1":"div";
                        W("<"+tag+" class=\"visual-text"+(b.Kind=="signature"?" visual-signature":"")+"\" style=\"text-align:"+b.Alignment+"\">");
                        if(b.Kind=="signature")W("<span>");
                        T(b.Text);
                        if(b.Kind=="signature")W("</span>");
                        W("</"+tag+">");break;
                    case "divider":W("<hr/>");break;
                    case "spacer":
                        if(b.HeightMm is not int height||height is <4 or >120)throw Denied();
                        W("<div style=\"height:");Number(height);W("mm\"></div>");break;
                    case "pageBreak":W("<div class=\"visual-break\"></div>");break;
                    case "data":
                        if(b.DatasetIndices==null||b.DatasetIndices.Count==0)throw Denied();
                        foreach(var index in b.DatasetIndices)
                        {
                            if(index<0||index>=document.Datasets.Count)throw Denied();
                            WriteDataset(document.Datasets[index]);
                        }
                        break;
                    case "chart":IndependentPrintVisualChart.Write(b.Chart??throw Denied(),output,ct);break;
                    default:throw Denied();
                }
            }
        }
        W("</body></html>");ct.ThrowIfCancellationRequested();
    }
}
