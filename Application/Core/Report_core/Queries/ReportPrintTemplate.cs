using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// A page template for the existing ordinary and saved-pivot PDF renderer.
// No template means the original automatic page sizing and appearance.
public sealed record ReportPrintTemplate(string Paper,string Orientation,int MarginMm,string Title,string HeaderText,
    string FooterText,string HeaderColor,bool ShowSummary,bool ShowPageNumbers,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ReportPrintLayout? Layout=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ChartPlacement=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] PrintFontReference? Font=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ReportPrintPlacement? ElementPlacement=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ReportExcelTemplate? Excel=null);
public sealed record ReportPrintLayout(string TitleAlignment,string HeaderAlignment,string FooterAlignment,string LogoAlignment,
    int TitleSize,int BodySize,string TitleColor,string? LogoPng=null);
public sealed record ReportPrintTemplateUpdate(bool Remove,ReportPrintTemplate? Definition);

public static class ReportPrintTemplateContract
{
    public static ReportPrintTemplate Validate(ReportPrintTemplate value)
    {
        static bool Text(string? text,int max)=>text!=null&&text.Length<=max&&!text.Any(char.IsControl);
        if(value.ChartPlacement is not (null or "none" or "before" or "after")||
            value.Paper is not ("auto" or "A4" or "A3" or "A2")||
            value.Orientation is not ("portrait" or "landscape")||
            (value.Paper=="auto"&&value.Orientation!="landscape")||
            value.MarginMm is <6 or >20||
            !Text(value.Title,160)||!Text(value.HeaderText,160)||!Text(value.FooterText,120)||
            value.HeaderColor==null||value.HeaderColor.Length!=7||value.HeaderColor[0]!='#'||!value.HeaderColor.Skip(1).All(Uri.IsHexDigit))
            throw new ServiceExeption("قالب چاپ گزارش معتبر نیست.");
        if(value.Font is {} reference)
        {
            IndependentPrintFontRegistryContract.Reference(reference.FamilyId,reference.VersionId);
            if(reference.FamilyId.StartsWith("custom-",StringComparison.Ordinal))CustomPrintFontContract.CheckReference(reference);
        }
        if(value.ElementPlacement!=null)ReportPrintPlacementContract.Validate(value.ElementPlacement);
        var excel=value.Excel is {} settings?ReportExcelTemplateContract.Validate(settings):null;
        var layout=value.Layout;
        if(layout!=null)
        {
            if(!Alignment(layout.TitleAlignment)||!Alignment(layout.HeaderAlignment)||!Alignment(layout.FooterAlignment)||!Alignment(layout.LogoAlignment)||
                layout.TitleSize is <18 or >32||layout.BodySize is <12 or >20||!Color(layout.TitleColor)||!ValidLogo(layout.LogoPng))
                throw new ServiceExeption("چیدمان قالب چاپ گزارش معتبر نیست.");
            layout=layout with{TitleColor=layout.TitleColor.ToLowerInvariant()};
        }
        return value with{Title=value.Title.Trim(),HeaderText=value.HeaderText.Trim(),FooterText=value.FooterText.Trim(),HeaderColor=value.HeaderColor.ToLowerInvariant(),Layout=layout,Excel=excel};
    }
    private static bool Alignment(string? value)=>value is "left" or "center" or "right";
    private static bool Color(string? value)=>value is {Length:7}&&value[0]=='#'&&value.Skip(1).All(Uri.IsHexDigit);

    // Logos are normalized to small raster PNGs in the designer. No remote sources, SVGs or HTML.
    private static bool ValidLogo(string? value)
    {
        if(value==null)return true;
        const int maxBytes=65536;
        const string prefix="data:image/png;base64,";
        if(!value.StartsWith(prefix,StringComparison.Ordinal)||value.Length>prefix.Length+((maxBytes+2)/3)*4)return false;
        var encoded=value[prefix.Length..];
        if(encoded.Length==0||encoded.Length%4!=0||encoded.Any(char.IsWhiteSpace))return false;
        byte[] bytes;
        try{bytes=Convert.FromBase64String(encoded);}catch(FormatException){return false;}
        if(bytes.Length<33||bytes.Length>maxBytes||Convert.ToBase64String(bytes)!=encoded)return false;
        var span=bytes.AsSpan();
        if(!span[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||
            !span.Slice(8,8).SequenceEqual(new byte[]{0,0,0,13,73,72,68,82}))return false;
        var width=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(span.Slice(16,4));
        var height=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(span.Slice(20,4));
        if(width is 0 or >384||height is 0 or >192)return false;
        var offset=8;var hasData=false;
        while(offset+12<=span.Length)
        {
            var length=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(span.Slice(offset,4));
            if(length>(uint)(span.Length-offset-12))return false;
            var kind=span.Slice(offset+4,4);
            if(kind.SequenceEqual("IDAT"u8)&&length>0)hasData=true;
            offset+=12+(int)length;
            if(kind.SequenceEqual("IEND"u8))return length==0&&hasData&&offset==span.Length;
        }
        return false;
    }
}
