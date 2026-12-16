using System.Globalization;
using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Build the existing safe print DTO from a server-owned, revision-pinned matrix.
// Each horizontal band repeats row identity and keeps whole measure groups.
// Subtotals and grand totals are copied, never recomputed from pivot cells.
public static class IndependentPivotPdf
{
    private static ServiceExeption Denied()=>new("ساخت سند PDF جدول متقاطع امکان‌پذیر نیست یا از محدودیت مجاز عبور کرده است.");
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    public static IndependentPdfDocument Build(IndependentSavedPivotPreview saved,
        IndependentPrintSettings? settings=null,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var page=IndependentPrintSettingsContract.Resolve(settings);
        var matrix=new List<string?[]>();
        IndependentPivotMatrix.Visit(saved,row=>matrix.Add(row),ct);
        var result=saved.Result;
        var count=result.Measures.Count;
        var groups=result.Columns.Count+1; // final group is row totals
        const int scopeWidth=96,keyWidth=144;
        var available=page.PrintableWidthPixels-scopeWidth-keyWidth;
        var valueWidth=Math.Min(96,available/count);
        // Reject unprintably narrow paper rather than split or hide measures.
        if(valueWidth<64)throw Denied();
        var perBand=available/(valueWidth*count);
        var bandCount=(groups+perBand-1)/perBand;
        if(bandCount>128)throw Denied();
        var datasets=new List<IndependentPdfDataset>(bandCount);
        long projectedBytes=0;
        void Charge(IEnumerable<string?> values)
        {
            foreach(var value in values)
            {
                projectedBytes+=64L+(value==null?0:Encoding.UTF8.GetByteCount(value));
                if(projectedBytes>24_000_000)throw Denied();
            }
        }
        for(var start=0;start<groups;start+=perBand)
        {
            ct.ThrowIfCancellationRequested();
            var length=Math.Min(perBand,groups-start);
            var offset=2+start*count;
            var width=2+length*count;
            var columns=new[]{new IndependentPdfColumn(scopeWidth,"start"),new IndependentPdfColumn(keyWidth,"start")}
                .Concat(Enumerable.Repeat(new IndependentPdfColumn(valueWidth,"end"),length*count)).ToArray();
            var headers=new List<IndependentPdfCell>{
                new(0,0,2,1,matrix[0][0]),new(0,1,2,1,matrix[0][1])};
            for(var g=0;g<length;g++)
            {
                headers.Add(new(0,2+g*count,1,count,matrix[0][offset+g*count]));
                for(var m=0;m<count;m++)
                    headers.Add(new(1,2+g*count+m,1,1,matrix[1][offset+g*count+m]));
            }
            Charge(headers.Select(h=>h.Text));
            string?[] Slice(string?[] row)
                =>row.Take(2).Concat(row.Skip(offset).Take(length*count).Select(v=>v??"NULL")).ToArray();
            var rows=new List<IReadOnlyList<string?>>(result.Rows.Count);
            for(var r=2;r<matrix.Count-1;r++)
            {
                ct.ThrowIfCancellationRequested();
                var projected=Slice(matrix[r]);Charge(projected);
                rows.Add(Array.AsReadOnly(projected));
            }
            var totalValues=Slice(matrix[^1]);Charge(totalValues);
            var totals=totalValues.Select((v,i)=>new IndependentPdfCell(0,i,1,1,v)).ToArray();
            var footer=new IndependentPdfFooter("dataset",1,new[]{new IndependentPdfSummary(
                result.SourceRows,Array.Empty<IndependentPdfKey>(),totals)});
            var label="بخش جدول متقاطع "+(datasets.Count+1).ToString(CultureInfo.InvariantCulture)+
                " از "+bandCount.ToString(CultureInfo.InvariantCulture)+" | تعداد ردیف مبنا: "+
                result.SourceRows.ToString(CultureInfo.InvariantCulture);
            datasets.Add(new(label,columns,2,headers.AsReadOnly(),true,rows.AsReadOnly(),footer,Math.Min(100,rows.Count)));
        }
        var document=new IndependentPdfDocument("جدول متقاطع",datasets.AsReadOnly()){
            PrintSettings=settings==null?null:page.Settings};
        if(JsonSerializer.SerializeToUtf8Bytes(document,Json).Length>24_000_000)throw Denied();
        ct.ThrowIfCancellationRequested();
        return document;
    }
}
