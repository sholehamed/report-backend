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
