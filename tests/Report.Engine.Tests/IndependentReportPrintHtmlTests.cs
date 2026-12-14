using System.Xml.Linq;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentReportPrintHtmlTests
{
    private static IndependentPdfDataset Dataset(string scope="visibleRows",bool repeat=true)
    {
        var cols=new[]{new IndependentPdfColumn(600,"start"),new IndependentPdfColumn(600,"end")};
        var heads=new[]{new IndependentPdfCell(0,0,1,2,"سربرگ"),
            new IndependentPdfCell(1,0,1,1,"عنوان"),new IndependentPdfCell(1,1,1,1,"مقدار")};
        var rows=Enumerable.Range(0,104).Select(i=>(IReadOnlyList<string?>)new string?[]{
            "ردیف "+i,"مقدار "+i}).ToArray();
        var summary=new IndependentPdfSummary(scope=="visibleRows"?100:104,
            scope=="group"?new[]{new IndependentPdfKey("گروه",null)}:Array.Empty<IndependentPdfKey>(),
            new[]{new IndependentPdfCell(0,0,1,2,scope=="visibleRows"?"1234":"1283.36")});
        return new("مجموعه",cols,2,heads,repeat,rows,new(scope,1,new[]{summary}),100);
    }

    private static XDocument Render(IndependentPdfDocument doc)
    {
        using var writer=new StringWriter();
        IndependentReportPrintHtml.Write(doc,writer);
        return XDocument.Parse(writer.ToString());
    }

    [Fact]
    public void PrintsAllRowsAcrossContiguousBandsAndLabelsSampleTotals()
    {
        var doc=Render(new("گزارش",new[]{Dataset()}));
        var sections=doc.Descendants("section").ToArray();
        Assert.Equal(2,sections.Length);
        for(var i=0;i<sections.Length;i++)
        {
            var data=sections[i].Elements("table").Single(t=>(string?)t.Attribute("class")=="data");
            Assert.Equal(104,data.Element("tbody")!.Elements("tr").Count());
            Assert.Equal(i==0?"ردیف 103":"مقدار 103",data.Element("tbody")!.Elements("tr").Last().Value);
            Assert.Equal("1",(string?)data.Descendants("th").First().Attribute("colspan"));
            Assert.Contains("ادامه سلول ادغام‌شده",data.Descendants("th").First().Value);
            Assert.Contains("فقط نمونه پیش‌نمایش (نه کل خروجی)",sections[i].Value);
            Assert.Contains("تعداد ردیف مبنا: 100",sections[i].Value);
            Assert.Contains("1234",sections[i].Elements("table").Last().Value);
        }
    }

    [Fact]
    public void PreservesHeaderAndFooterGeometryWhenColumnsFit()
    {
        var d=Dataset("group",false) with{
            Columns=new[]{new IndependentPdfColumn(200,"start"),new IndependentPdfColumn(300,"center")}};
        var doc=Render(new("گزارش",new[]{d}));
        var section=Assert.Single(doc.Descendants("section"));
        var data=section.Elements("table").First();
        Assert.Equal("once",(string?)data.Element("thead")!.Attribute("class"));
        Assert.Equal("2",(string?)data.Descendants("th").First().Attribute("colspan"));
        Assert.Equal("center",(string?)data.Element("tbody")!.Elements("tr").First().Elements("td").Last().Attribute("class"));
        Assert.Equal("width:40%",(string?)data.Descendants("col").First().Attribute("style"));
        Assert.Contains("گروه: NULL",section.Value);
        Assert.Contains("1283.36",section.Elements("table").Last().Value);
        Assert.Equal("2",(string?)section.Elements("table").Last().Descendants("td").Single().Attribute("colspan"));
    }

    [Fact]
    public void TreatsAllReportContentAsTextNotExecutableMarkup()
    {
        var payload="<script>alert(1)</script><img src=\"https://example.invalid/x\"/>";
        var d=Dataset() with{Label=payload,Rows=new IReadOnlyList<string?>[]{new string?[]{payload,"&"}},Footer=null};
        var doc=Render(new(payload,new[]{d}));
        Assert.Empty(doc.Descendants("script"));Assert.Empty(doc.Descendants("img"));
        Assert.Contains(payload,doc.Descendants("h1").First().Value);
        Assert.Equal(payload,doc.Descendants("td").First().Value);
        Assert.Contains("default-src 'none'",doc.Descendants("meta").Last().Attribute("content")!.Value);
    }

    [Fact]
    public void EmptyDataAndCancellationAreExplicit()
    {
        var d=Dataset("group") with{Rows=Array.Empty<IReadOnlyList<string?>>(),PreviewSampleRowCount=0,
            Footer=new("group",1,Array.Empty<IndependentPdfSummary>())};
        var doc=Render(new("گزارش",new[]{d}));
        Assert.Contains("هیچ رکوردی مطابق فیلترها یافت نشد",doc.Root!.Value);
        Assert.Contains("گروهی برای این مجموعه داده وجود ندارد",doc.Root.Value);
        using var ct=new CancellationTokenSource();ct.Cancel();
        using var writer=new StringWriter();
        Assert.ThrowsAny<OperationCanceledException>(()=>IndependentReportPrintHtml.Write(new("گزارش",new[]{d}),writer,ct.Token));
    }
}
