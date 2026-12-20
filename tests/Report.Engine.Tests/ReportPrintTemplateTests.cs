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
    public void InvalidSizesAndTextAreRejected()
    {
        var template=Template();
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{MarginMm=0}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{Paper="custom"}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{Paper="auto"}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{HeaderColor="red"}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{FooterText=new string('x',121)}));
        Assert.Throws<ServiceExeption>(()=>ReportPrintTemplateContract.Validate(template with{Title="a\nb"}));
    }
}
