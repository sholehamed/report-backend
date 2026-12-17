using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Accept only the server-owned snapshot. No HTTP request binding or source reads here.
public static class IndependentReportCsvArchive
{
    private const long MaxBytes=24_000_000;
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static readonly Regex NegativeNumber=new(@"\A-[0-9]+(?:\.[0-9]+)?\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static ServiceExeption Denied()=>new("ساخت فایل CSV گزارش امکان‌پذیر نیست یا از محدودیت مجاز عبور کرده است.");

    public static byte[] Render(IndependentExportSnapshot snapshot,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(snapshot==null||snapshot.ReportGuid==Guid.Empty||snapshot.Datasets==null||
            snapshot.Datasets.Count is <1 or >IndependentExpressionExportPresentation.MaxSections||
            snapshot.Datasets.Count(d=>!d.Calculated) is <1 or >8)throw Denied();
        using var buffer=new MemoryStream();
        long bytes=0;
        using(var archive=new ZipArchive(buffer,ZipArchiveMode.Create,true))
        {
            void Write(string name,Action<Action<IEnumerable<string?>>> content)
            {
                ct.ThrowIfCancellationRequested();
                using var stream=archive.CreateEntry(name,CompressionLevel.Fastest).Open();
                var bom=new byte[]{0xef,0xbb,0xbf};
                bytes+=bom.Length;stream.Write(bom);
                content(row=>{
                    ct.ThrowIfCancellationRequested();
                    var line=string.Join(",",row.Select(Quote))+"\r\n";
                    var count=Utf8.GetByteCount(line);
                    bytes+=count;if(bytes>MaxBytes)throw Denied();
                    stream.Write(Utf8.GetBytes(line));
                });
            }
            var index=new List<string?[]>();
            var totalRows=0;
            long totalCells=0;
            for(var i=0;i<snapshot.Datasets.Count;i++)
            {
                var d=snapshot.Datasets[i];
                var width=d.Columns.Count;
                if(width is <1 or >64||d.Rows.Count>10_000||d.PreviewSampleRowCount!=Math.Min(100,d.Rows.Count))throw Denied();
                totalRows+=d.Rows.Count;totalCells+=(long)d.Rows.Count*width;
                if(totalRows>20_000||totalCells>500_000)throw Denied();
                var prefix="dataset-"+(i+1).ToString("D3",CultureInfo.InvariantCulture);
                var table=d.Table;if(d.Calculated&&table!=null)throw Denied();
                IndependentExpressionExportPresentation.ValidateRules(d.ToneRules,width);
                var header=table?.Header;
                var leafLabels=d.Columns.Select(c=>c.Label).ToArray();
                if(header!=null)
                {
                    if(header.Layout.DatasetGuid!=d.DatasetGuid||header.Layout.Columns.Count!=width||
                        !header.Layout.Columns.Select(c=>c.Field.Ordinal).SequenceEqual(d.Columns.Select(c=>c.Ordinal)))throw Denied();
                    leafLabels=header.HeaderCells.Where(c=>c.ColumnGuid.HasValue).OrderBy(c=>c.Column).Select(c=>c.Label).ToArray();
                    if(leafLabels.Length!=width)throw Denied();
                }
                Write(prefix+".csv",row=>{
                    if(header==null)row(leafLabels);
                    else
                    {
                        if(header.HeaderRows is <1 or >8)throw Denied();
                        var grid=new string?[header.HeaderRows][];
                        for(var r=0;r<grid.Length;r++)grid[r]=new string?[width];
                        foreach(var cell in header.HeaderCells)
                        {
                            if(cell.Row<0||cell.Row>=grid.Length||cell.Column<0||cell.Column>=width||
                                cell.RowSpan<1||cell.RowSpan>grid.Length-cell.Row||
                                cell.ColSpan<1||cell.ColSpan>width-cell.Column)throw Denied();
                            grid[cell.Row][cell.Column]=cell.Label;
                        }
                        foreach(var r in grid)row(r);
                    }
                    foreach(var values in d.Rows)
                    {
                        if(values.Count!=width)throw Denied();
                        row(values);
                    }
                });
                string? summary=null;
                var scope=table?.Footer?.Scope;
                if(scope!=null)
                {
                    summary=prefix+"-summary.csv";
                    Write(summary,row=>{
                        string?[] FooterRow(IReadOnlyList<TableFooterValue> cells,int r)
                        {
                            var values=new string?[width];
                            foreach(var c in cells.Where(c=>c.Row==r))
                            {
                                if(c.Column<0||c.Column>=width||c.ColSpan<1||c.ColSpan>width-c.Column)throw Denied();
                                values[c.Column]=c.Value;
                            }
                            return values;
                        }
                        var footerRows=table!.Footer!.Rows.Count;
                        if(footerRows is <1 or >8)throw Denied();
                        if(scope=="group")
                        {
                            var keys=table.Grouping?.KeyColumnGuids??throw Denied();
                            if(keys.Count is <1 or >4||table.Groups.Count>256)throw Denied();
                            var labels=keys.Select(k=>{
                                var pos=Array.FindIndex(header!.Layout.Columns.ToArray(),c=>c.ColumnGuid==k);
                                if(pos<0)throw Denied();
                                return leafLabels[pos];
                            }).ToArray();
                            row(labels.SelectMany(l=>new[]{"کلید: "+l,"نوع کلید"}).Concat(new[]{"تعداد ردیف گروه","ردیف پابرگ"}).Concat(leafLabels));
                            foreach(var group in table.Groups)
                            {
                                if(group.Key.Count!=keys.Count)throw Denied();
                                var keyFields=group.Key.SelectMany(v=>new string?[]{v,v==null?"NULL":"value"}).ToArray();
                                for(var r=0;r<footerRows;r++)
                                    row(keyFields.Concat(new[]{Number(group.RowCount),Number(r+1)}).Concat(FooterRow(group.Cells,r)));
                            }
                        }
                        else if(scope is "dataset" or "visibleRows")
                        {
                            row(new[]{"محدوده محاسبه","تعداد ردیف مبنا","ردیف پابرگ"}.Concat(leafLabels));
                            for(var r=0;r<footerRows;r++)
                                row(new[]{ScopeLabel(scope),Number(scope=="dataset"?d.Rows.Count:d.PreviewSampleRowCount),Number(r+1)}
                                    .Concat(FooterRow(table.Cells,r)));
                        }
                        else throw Denied();
                    });
                }
                index.Add(new[]{snapshot.Name,d.Label,prefix+".csv",summary,Number(d.Rows.Count),
                    Number(d.PreviewSampleRowCount),ScopeLabel(scope),Number(header?.HeaderRows??1)});
            }
            Write("report-index.csv",row=>{
                row(new[]{"گزارش","مجموعه داده","فایل داده","فایل خلاصه","تعداد ردیف خروجی","تعداد ردیف نمونه","محدوده پابرگ","تعداد ردیف سربرگ"});
                foreach(var r in index)row(r);
            });
        }
        ct.ThrowIfCancellationRequested();
        if(buffer.Length>MaxBytes+100_000)throw Denied();
        return buffer.ToArray();
    }

    private static string Number(int n)=>n.ToString(CultureInfo.InvariantCulture);
    public static string ScopeLabel(string? scope)=>scope switch
    {
        "dataset"=>"کل داده مجاز",
        "visibleRows"=>"فقط نمونه پیش‌نمایش (نه کل خروجی)",
        "group"=>"گروه‌های کل داده مجاز",
        null=>"",
        _=>throw Denied()
    };
    public static string Quote(string? input)
    {
        var value=input??"";
        var first=0;
        while(first<value.Length&&(char.IsWhiteSpace(value[first])||char.IsControl(value[first])||
            char.GetUnicodeCategory(value[first])==UnicodeCategory.Format))first++;
        // Quoting alone does not stop spreadsheet formula evaluation. Keep canonical
        // negative numbers intact; neutralize expression-like text and leading controls.
        if(value.Length>0&&(char.IsControl(value[0])||first<value.Length&&
            (value[first] is '=' or '+' or '-' or '@')&&!NegativeNumber.IsMatch(value)))
            value="'"+value;
        return "\""+value.Replace("\"","\"\"")+"\"";
    }
}
