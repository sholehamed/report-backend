using Application.Core.Report_core.Queries;
using Application.Common.Exceptions;
using Xunit;

namespace Report.Engine.Tests;

public class ReportPrintTemplateTests
{
    private static ReportPrintTemplate Template()=>new("A4","portrait",10,"عنوان گزارش","دانشگاه","واحد آمار","#176E69",true,true);
    [Fact]
    public void LegacyAndTemplateSettingsRoundTrip()
    {
        var legacy=DesignerSettingsDocument.Read("{\"positions\":{},\"joinModes\":{}}");
        Assert.Null(legacy.PrintTemplate);
        var id=Guid.NewGuid();
        var updated=legacy with{PrintTemplate=ReportPrintTemplateContract.Validate(Template()),GraphRevision=id};
        var read=DesignerSettingsDocument.Read(DesignerSettingsDocument.Write(updated));
        Assert.Equal("#176e69",read.PrintTemplate!.HeaderColor);
        Assert.Equal("عنوان گزارش",read.PrintTemplate.Title);
        Assert.Equal<Guid?>(id,read.GraphRevision);
        Assert.Equal(read.PrintTemplate,(read with{Positions=new()}).PrintTemplate);
        Assert.Null(DesignerSettingsDocument.Read(DesignerSettingsDocument.Write(read with{PrintTemplate=null})).PrintTemplate);
    }
    [Fact]
    public void LayoutAndRasterLogoRoundTripWithOldTemplateCompatibility()
    {
        var template=Template();
        Assert.Null(ReportPrintTemplateContract.Validate(template).Layout);
        var layout=new ReportPrintLayout("center","right","left","right",28,18,"#AABBCC","data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a6S0AAAAASUVORK5CYII=");
        var validated=ReportPrintTemplateContract.Validate(template with{Layout=layout});
        var restored=DesignerSettingsDocument.Read(DesignerSettingsDocument.Write(new(new(),new(),PrintTemplate:validated)));
        Assert.Equal(layout with{TitleColor="#aabbcc"},restored.PrintTemplate!.Layout);
        foreach(var invalid in new[]{layout with{TitleAlignment="invalid"},layout with{TitleSize=33},
            layout with{BodySize=11},layout with{TitleColor="red"},layout with{LogoPng="https://example.invalid/logo.png"},
            layout with{LogoPng="data:image/svg+xml;base64,PHN2Zz4="},layout with{LogoPng="data:image/png;base64,AAAA"},
            layout with{LogoPng=layout.LogoPng+"AAAA"}})
            Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{Layout=invalid}));
    }
    [Fact]
    public void FreePlacementRoundTripsAndRejectsOverlapOrMissingElements()
    {
        var blocks=new ReportPrintBlock[]{new("logo",0,0,22,100),new("title",24,0,76,40),
            new("header",24,42,76,28),new("summary",24,72,76,28),new("footer",0,0,70,100),new("pageNumber",72,0,28,100)};
        var placement=new ReportPrintPlacement(45,18,blocks);
        var template=ReportPrintTemplateContract.Validate(Template() with{ElementPlacement=placement});
        var read=DesignerSettingsDocument.Read(DesignerSettingsDocument.Write(new(new(),new(),PrintTemplate:template)));
        Assert.Equal(45,read.PrintTemplate!.ElementPlacement!.HeaderHeightMm);
        Assert.Equal(blocks,read.PrintTemplate.ElementPlacement.Blocks.ToArray());
        Assert.Throws<ServiceExeption>(()=>ReportPrintPlacementContract.Validate(placement with{HeaderHeightMm=100}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintPlacementContract.Validate(placement with{Blocks=blocks.Skip(1).ToArray()}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintPlacementContract.Validate(placement with{Blocks=blocks.Select(b=>b.Kind=="title"?b with{X=0}:b).ToArray()}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintPlacementContract.Validate(placement with{Blocks=blocks.Select(b=>b.Kind=="logo"?b with{Width=101}:b).ToArray()}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintPlacementContract.Validate(placement with{Blocks=blocks.Select(b=>b.Kind=="logo"?b with{Kind="title"}:b).ToArray()}));
    }
    [Fact]
    public void ExcelAppearanceIsOptionalValidatedAndIndependentOfPdf()
    {
        var excel=new ReportExcelTemplate("#123ABC","#EAF2F4","Tahoma",13,24,40,true,true,true,true,true,true," عنوان ");
        var template=ReportPrintTemplateContract.Validate(Template() with{Excel=excel});
        var read=DesignerSettingsDocument.Read(DesignerSettingsDocument.Write(new(new(),new(),PrintTemplate:template)));
        Assert.Equal(excel with{HeaderColor="#123abc",AlternateColor="#eaf2f4",Title="عنوان"},read.PrintTemplate!.Excel);
        Assert.Null(Template().Excel);
        Assert.Equal(Template().HeaderColor.ToLowerInvariant(),template.HeaderColor);
        foreach(var invalid in new[]{excel with{FontSize=99},excel with{FontName="unsupported"},excel with{HeaderColor="red"},
            excel with{AxisWidth=100},excel with{ColumnWidth=0},excel with{Title="a\nb"}})
            Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(Template() with{Excel=invalid}));
    }
    [Fact]
    public void InvalidSizesAndTextAreRejected()
    {
        var template=Template();
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{MarginMm=0}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{Font=new("vazirmatn","bad")}));
        var font=new PrintFontReference("vazirmatn",new string('a',64));
        Assert.Equal(font,DesignerSettingsDocument.Read(DesignerSettingsDocument.Write(new(new(),new(),PrintTemplate:template with{Font=font}))).PrintTemplate!.Font);
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{ChartPlacement="invalid"}));
        Assert.Equal("before",ReportPrintTemplateContract.Validate(template with{ChartPlacement="before"}).ChartPlacement);
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{Paper="custom"}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{Paper="auto"}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{HeaderColor="red"}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{FooterText=new string('x',121)}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{Title="a\nb"}));
    }
}
