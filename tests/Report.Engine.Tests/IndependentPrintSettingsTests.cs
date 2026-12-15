using System.Xml.Linq;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentPrintSettingsTests
{
    private static IndependentPdfDocument Document(IndependentPrintSettings? settings=null)=>new("گزارش",new[]{
        new IndependentPdfDataset("نمونه",Enumerable.Repeat(new IndependentPdfColumn(300,"start"),3).ToArray(),1,
            Enumerable.Range(0,3).Select(i=>new IndependentPdfCell(0,i,1,1,"HEAD-"+i)).ToArray(),true,
            new IReadOnlyList<string?>[]{new string?[]{"VALUE-0","VALUE-1","VALUE-2"}},null,1)}){PrintSettings=settings};

    private static string Html(IndependentPrintSettings? settings)
    {
        using var output=new StringWriter();
        IndependentReportPrintHtml.Write(Document(settings),output);
        return output.ToString();
    }

    [Fact]
    public void NullSettingsKeepExistingLandscapeDefaults()
    {
        var page=IndependentPrintSettingsContract.Resolve(null);
        Assert.Equal(297m,page.WidthMm);
        Assert.Equal(210m,page.HeightMm);
        Assert.Equal(1040,page.PrintableWidthPixels);
        var text=Html(null);
        Assert.Contains("@page {size:A4 landscape;margin:10mm}",text);
        Assert.Single(XDocument.Parse(text).Descendants("section"));
    }

    [Theory]
    [InlineData("A3","landscape",420,297)]
    [InlineData("A4","portrait",210,297)]
    [InlineData("A5","landscape",210,148)]
    public void StandardPaperRespectsOrientation(string paper,string orientation,int width,int height)
    {
        var page=IndependentPrintSettingsContract.Resolve(IndependentPrintSettingsContract.Default with{
            Paper=paper,Orientation=orientation
        });
        Assert.Equal((decimal)width,page.WidthMm);
        Assert.Equal((decimal)height,page.HeightMm);
    }

    [Fact]
    public void ConfiguredPageAndTypographyChangeBandsWithoutDiscardingData()
    {
        var settings=IndependentPrintSettingsContract.Default with{
            Paper="custom",CustomWidthMm=100,CustomHeightMm=150,Orientation="portrait",
            Margins=new(5,6,7,8),BodySizePt=12,TitleSizePt=18,HeaderSizePt=11,FooterSizePt=9
        };
        var page=IndependentPrintSettingsContract.Resolve(settings);
        Assert.Equal(325,page.PrintableWidthPixels);
        var html=Html(settings);
        Assert.Contains("@page{size:100mm 150mm;margin:5mm 6mm 7mm 8mm}",html);
        Assert.Contains("html{font-size:12pt}",html);
        Assert.Contains("h1{font-size:18pt}",html);
        Assert.Contains("thead th{font-size:11pt}",html);
        Assert.Contains("table.totals td{font-size:9pt}",html);
        var xml=XDocument.Parse(html);
        Assert.Equal(3,xml.Descendants("section").Count());
        for(var i=0;i<3;i++)
        {
            Assert.Single(xml.Descendants("bdi").Where(n=>n.Value=="VALUE-"+i));
            Assert.Single(xml.Descendants("bdi").Where(n=>n.Value=="HEAD-"+i));
        }
    }

    [Fact]
    public void RejectsUnknownVersionsUnsafeCssValuesAndImpossibleMargins()
    {
        var defaults=IndependentPrintSettingsContract.Default;
        foreach(var invalid in new[]{
            defaults with{ContractVersion=2},
            defaults with{Paper="A4; color:red"},
            defaults with{Orientation="landscape; color:red"},
            defaults with{Paper="A5",Margins=new(100,100,100,100)},
            defaults with{BodySizePt=0},
            defaults with{TitleSizePt=73},
            defaults with{CustomWidthMm=100},
            defaults with{Paper="custom",CustomWidthMm=49,CustomHeightMm=150},
            defaults with{Font=new("vazirmatn","latest")}
        })Assert.Throws<ServiceExeption>(()=>IndependentPrintSettingsContract.Resolve(invalid));
    }

    [Fact]
    public void ExplicitFontRequiresResolvedAsset()
    {
        var settings=IndependentPrintSettingsContract.Default with{
            Font=new("vazirmatn",new string('a',64))
        };
        Assert.Throws<ServiceExeption>(()=>Html(settings));
    }
}
