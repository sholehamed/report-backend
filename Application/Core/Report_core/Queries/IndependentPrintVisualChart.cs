using System.Globalization;
using System.Net;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Static print chart: bounded, trusted presentation values only. Plotted geometry
// is approximate; the accompanying table preserves exact evaluated strings.
internal static class IndependentPrintVisualChart
{
    private static ServiceExeption Denied()=>new("ساخت نمودار چاپی گزارش امکان‌پذیر نیست.");
    private static readonly string[] Colors={"#168c88","#557fc8","#b678ac","#c58c38","#727bc8","#5e9b62"};
    private static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    public static IndependentPdfChart Build(IndependentRenderedPivot pivot,IndependentVisualBlock block)
    {
        var def=pivot.Definition;var matrix=pivot.Result;
        var index=def.Measures.ToList().FindIndex(m=>m.MeasureGuid==block.MeasureGuid);
        if(index<0||block.ChartMode is not ("grouped" or "stacked")||
            (block.ChartMode=="stacked"&&def.Measures[index].Operation is not ("countRows" or "count" or "sum")))throw Denied();
        string Label(IReadOnlyList<string?> key)=>string.Join(" / ",key.Select(v=>v==null?"NULL":v==""?"متن خالی":v));
        var allRows=matrix.Rows.Where(r=>r.Key.Count==def.RowDimensions.Count).ToArray();
        var allColumns=matrix.Columns.Select((key,i)=>(key,i)).Where(x=>x.key.Count==def.ColumnDimensions.Count).ToArray();
        var rows=allRows.Take(8).ToArray();var columns=allColumns.Take(6).ToArray();
        return new(def.Measures[index].Label,block.ChartMode,matrix.SourceRows,
            allRows.Length>rows.Length||allColumns.Length>columns.Length,rows.Select(r=>Label(r.Key)).ToArray(),
            columns.Select(c=>new IndependentPdfChartSeries(Label(c.key),rows.Select(r=>r.Cells[c.i][index]).ToArray())).ToArray());
    }

    public static void Write(IndependentPdfChart chart,TextWriter output,CancellationToken ct)
    {
        if(chart.Mode is not ("grouped" or "stacked")||chart.Labels.Count>8||chart.Series.Count>6||
            chart.Series.Any(s=>s.Values.Count!=chart.Labels.Count))throw Denied();
        void W(string s)=>output.Write(s);
        void T(string? s)=>W(WebUtility.HtmlEncode(s??"NULL"));
        string N(double n)=>n.ToString("0.###",Inv);
        W("<section class=\"visual-chart\"><h2>");T(chart.Title);W("</h2><p class=\"meta\">");
        T(chart.Mode=="stacked"?"ستون‌های انباشته":"ستون‌های گروهی");W(" | تعداد ردیف مبنا: ");W(chart.SourceRows.ToString(Inv));
        if(chart.Partial)W(" | نمایش بخشی از دسته‌ها (حداکثر ۸×۶)");
        W("</p>");
        if(chart.Labels.Count==0||chart.Series.Count==0){W("<p>داده‌ای برای نمودار وجود ندارد.</p></section>");return;}
        var values=chart.Series.Select(s=>s.Values.Select(v=>{
            if(v==null)return (double?)null;
            if(!double.TryParse(v,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,Inv,out var n)||!double.IsFinite(n))throw Denied();
            return (double?)n;
        }).ToArray()).ToArray();
        var stacked=chart.Mode=="stacked";
        var bars=new List<(int Row,int Series,double From,double To)>();
        for(var r=0;r<chart.Labels.Count;r++)
        {
            double pos=0,neg=0;
            for(var c=0;c<chart.Series.Count;c++)
            {
                if(values[c][r] is not double v)continue;
                var from=stacked?(v<0?neg:pos):0;
                var to=from+v;
                if(stacked){if(v<0)neg=to;else pos=to;}
                bars.Add((r,c,from,to));
            }
        }
        var min=Math.Min(0,bars.SelectMany(b=>new[]{b.From,b.To}).DefaultIfEmpty().Min());
        var max=Math.Max(0,bars.SelectMany(b=>new[]{b.From,b.To}).DefaultIfEmpty().Max());
        if(!double.IsFinite(max-min))throw Denied();
        double Y(double value)=>12+(max-value)/(max==min?1:max-min)*160;
        var group=560d/chart.Labels.Count;var barWidth=group*.78/(stacked?1:chart.Series.Count);
        W("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100%\" viewBox=\"0 0 600 200\" role=\"img\" aria-label=\"نمودار ستونی\">");
        W("<line x1=\"20\" x2=\"580\" y1=\""+N(Y(0))+"\" y2=\""+N(Y(0))+"\" stroke=\"#718096\"/>");
        foreach(var b in bars)
        {
            ct.ThrowIfCancellationRequested();
            var x=20+group*b.Row+group*.11+(stacked?0:b.Series*barWidth);
            W("<rect x=\""+N(x)+"\" y=\""+N(Math.Min(Y(b.From),Y(b.To)))+"\" width=\""+N(barWidth*.94)+
                "\" height=\""+N(Math.Abs(Y(b.To)-Y(b.From)))+"\" fill=\""+Colors[b.Series]+"\"/>");
        }
        for(var r=0;r<chart.Labels.Count;r++)
        {
            W("<text x=\""+N(20+group*(r+.5))+"\" y=\"192\" text-anchor=\"middle\" font-size=\"10\">"+(r+1).ToString(Inv)+"</text>");
        }
        W("</svg><table class=\"chart-values\"><thead><tr><th>گروه</th>");
        for(var c=0;c<chart.Series.Count;c++)
        {
            W("<th><span style=\"color:"+Colors[c]+"\">■</span> ");T(chart.Series[c].Label);W("</th>");
        }
        W("</tr></thead><tbody>");
        for(var r=0;r<chart.Labels.Count;r++)
        {
            W("<tr><th>");W((r+1).ToString(Inv));W(" · ");T(chart.Labels[r]);W("</th>");
            foreach(var s in chart.Series){W("<td><bdi>");T(s.Values[r]);W("</bdi></td>");}
            W("</tr>");
        }
        W("</tbody></table></section>");
    }
}
