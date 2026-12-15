using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record PrintMargins(int TopMm,int RightMm,int BottomMm,int LeftMm);
public sealed record IndependentPrintSettings(int ContractVersion,PrintFontReference? Font,
    string Paper,string Orientation,PrintMargins Margins,int BodySizePt,int TitleSizePt,
    int HeaderSizePt,int FooterSizePt,int? CustomWidthMm=null,int? CustomHeightMm=null);
public sealed record ResolvedPrintPage(IndependentPrintSettings Settings,decimal WidthMm,decimal HeightMm,int PrintableWidthPixels);

public static class IndependentPrintSettingsContract
{
    public const int Version=1;
    public static IndependentPrintSettings Default=>new(Version,null,"A4","landscape",new(10,10,10,10),10,15,10,10);
    private static ServiceExeption Denied()=>new("تنظیمات چاپ گزارش معتبر نیست.");

    public static ResolvedPrintPage Resolve(IndependentPrintSettings? settings)
    {
        var s=settings??Default;
        if(s.ContractVersion!=Version||s.Margins==null||
            s.Orientation is not ("portrait" or "landscape")||
            new[]{s.BodySizePt,s.TitleSizePt,s.HeaderSizePt,s.FooterSizePt}.Any(x=>x is <6 or >72)||
            new[]{s.Margins.TopMm,s.Margins.RightMm,s.Margins.BottomMm,s.Margins.LeftMm}.Any(x=>x is <0 or >100))
            throw Denied();
        if(s.Font!=null)
        {
            IndependentPrintFontRegistryContract.Reference(s.Font.FamilyId,s.Font.VersionId);
            if(s.Font.FamilyId.StartsWith("custom-",StringComparison.Ordinal))CustomPrintFontContract.CheckReference(s.Font);
        }
        if(s.Paper!="custom"&&(s.CustomWidthMm.HasValue||s.CustomHeightMm.HasValue))throw Denied();
        (decimal width,decimal height)=s.Paper switch
        {
            "A3"=>(297m,420m),"A4"=>(210m,297m),"A5"=>(148m,210m),
            "Letter"=>(215.9m,279.4m),"Legal"=>(215.9m,355.6m),
            "custom" when s.CustomWidthMm is >=50 and <=1000&&s.CustomHeightMm is >=50 and <=1000
                =>(s.CustomWidthMm.Value,s.CustomHeightMm.Value),
            _=>throw Denied()
        };
        // Orientation describes the physical long/short edge even for custom sizes.
        if((s.Orientation=="landscape"&&width<height)||(s.Orientation=="portrait"&&width>height))
            (width,height)=(height,width);
        var available=width-s.Margins.LeftMm-s.Margins.RightMm;
        if(available<25||height-s.Margins.TopMm-s.Margins.BottomMm<25)throw Denied();
        var pixels=settings==null?1040:(int)Math.Floor(available*96m/25.4m);
        return new(s,width,height,pixels);
    }
}
