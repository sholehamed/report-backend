using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// A bounded, matrix-shaped CSV of the server-owned saved pivot result.
// Never recompute totals from the visible cells (subtotals and ratios overlap).
// This is an internal rendering step; no HTTP route accepts a matrix from a client.
public static class IndependentPivotCsv
{
    private const int MaxBytes=24_000_000;
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static readonly JsonSerializerOptions KeyJson=new(){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    private static readonly Regex Number=new(@"\A-?[0-9]+(?:\.[0-9]+)?\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static ServiceExeption Denied()=>new("ساخت فایل CSV جدول متقاطع امکان‌پذیر نیست یا از محدودیت مجاز عبور کرده است.");

    public static byte[] Render(IndependentSavedPivotPreview saved,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(saved==null||saved.ReportGuid==Guid.Empty||saved.RevisionGuid==Guid.Empty||
            saved.Result is not {} result||result.DatasetGuid==Guid.Empty||result.SourceRows<0||
            result.SourceRows>ReportTableFooterContract.MaxRows||result.Measures==null||result.Columns==null||
            result.Rows==null||result.ColumnTotals==null||result.GrandTotals==null||
            result.Measures.Count is <1 or >ReportAdvancedPivotContract.MaxMeasures||
            result.Rows.Count>ReportPivotContract.MaxRowCategories*ReportAdvancedPivotContract.MaxDimensions||
            result.Columns.Count>ReportPivotContract.MaxColumnCategories*ReportAdvancedPivotContract.MaxDimensions||
            result.ColumnTotals.Count!=result.Columns.Count||
            (long)(result.Rows.Count+1)*(result.Columns.Count+1)*result.Measures.Count>ReportAdvancedPivotContract.MaxValues||
            (result.SourceRows==0?(result.Rows.Count!=0||result.Columns.Count!=0):(result.Rows.Count==0||result.Columns.Count==0)))throw Denied();
        var ids=new HashSet<Guid>();
        foreach(var m in result.Measures)
            if(m==null||m.MeasureGuid==Guid.Empty||!ids.Add(m.MeasureGuid)||
                string.IsNullOrWhiteSpace(m.Label)||m.Label.Length>256||m.Label.Any(char.IsControl))throw Denied();
        var width=2+(result.Columns.Count+1)*result.Measures.Count;
        var count=result.Measures.Count;
        string Key(IReadOnlyList<string?> key)
        {
            if(key==null||key.Count is <1 or >ReportAdvancedPivotContract.MaxDimensions||key.Any(v=>v?.Length>256))throw Denied();
            // The engine already verifies Unicode. JSON tuples retain null, empty,
            // delimiters and literal words such as NULL without ambiguity.
            return JsonSerializer.Serialize(key,KeyJson);
        }
        var columnKeys=result.Columns.Select(Key).ToArray();
        if(columnKeys.Distinct(StringComparer.Ordinal).Count()!=columnKeys.Length)throw Denied();
        var colDepth=result.Columns.Select(k=>k.Count).DefaultIfEmpty(0).Max();
        if(result.Rows.Any(r=>r==null||r.Key==null))throw Denied();
        var rowDepth=result.Rows.Select(r=>r.Key.Count).DefaultIfEmpty(0).Max();
        IEnumerable<string?> Values(IReadOnlyList<string?> values)
        {
            if(values==null||values.Count!=count)throw Denied();
            foreach(var value in values)
            {
                if(value!=null&&(value.Length is <1 or >128||!Number.IsMatch(value)))throw Denied();
                yield return value;
            }
        }
        using var buffer=new MemoryStream();
        buffer.Write(new byte[]{0xef,0xbb,0xbf});
        void Write(IEnumerable<string?> fields)
        {
            ct.ThrowIfCancellationRequested();
            var row=fields.ToArray();
            if(row.Length!=width)throw Denied();
            var line=string.Join(",",row.Select(IndependentReportCsvArchive.Quote))+"\r\n";
            var bytes=Utf8.GetByteCount(line);
            if(buffer.Length+bytes>MaxBytes)throw Denied();
            buffer.Write(Utf8.GetBytes(line));
        }
        var headers=result.Columns.SelectMany((k,i)=>Enumerable.Repeat(
            (k.Count<colDepth?"جمع میانی ستون: ":"ستون: ")+columnKeys[i],count));
        Write(new[]{"نوع سطر","کلید سطر"}.Concat(headers).Concat(Enumerable.Repeat("جمع سطر",count)));
        Write(new[]{"",""}.Concat(Enumerable.Range(0,result.Columns.Count+1).SelectMany(_=>result.Measures.Select(m=>m.Label))));
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in result.Rows)
        {
            ct.ThrowIfCancellationRequested();
            var key=Key(row.Key);
            if(!seen.Add(key)||row.Cells==null||row.Cells.Count!=result.Columns.Count)throw Denied();
            Write(new[]{row.Key.Count<rowDepth?"جمع میانی سطر":"سطر",key}
                .Concat(row.Cells.SelectMany(Values)).Concat(Values(row.Totals)));
        }
        Write(new[]{"جمع کل",""}.Concat(result.ColumnTotals.SelectMany(Values)).Concat(Values(result.GrandTotals)));
        ct.ThrowIfCancellationRequested();
        return buffer.ToArray();
    }
}
