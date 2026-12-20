using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// A page template for the existing ordinary and saved-pivot PDF renderer.
// No template means the original automatic page sizing and appearance.
public sealed record ReportPrintTemplate(string Paper,string Orientation,int MarginMm,string Title,string HeaderText,
    string FooterText,string HeaderColor,bool ShowSummary,bool ShowPageNumbers);
public sealed record ReportPrintTemplateUpdate(bool Remove,ReportPrintTemplate? Definition);

public static class ReportPrintTemplateContract
{
    public static ReportPrintTemplate Validate(ReportPrintTemplate value)
    {
        static bool Text(string? text,int max)=>text!=null&&text.Length<=max&&!text.Any(char.IsControl);
        if(value.Paper is not ("auto" or "A4" or "A3" or "A2")||
            value.Orientation is not ("portrait" or "landscape")||
            (value.Paper=="auto"&&value.Orientation!="landscape")||
            value.MarginMm is <6 or >20||
            !Text(value.Title,160)||!Text(value.HeaderText,160)||!Text(value.FooterText,120)||
            value.HeaderColor==null||value.HeaderColor.Length!=7||value.HeaderColor[0]!='#'||!value.HeaderColor.Skip(1).All(Uri.IsHexDigit))
            throw new ServiceExeption("قالب چاپ گزارش معتبر نیست.");
        return value with{Title=value.Title.Trim(),HeaderText=value.HeaderText.Trim(),FooterText=value.FooterText.Trim(),HeaderColor=value.HeaderColor.ToLowerInvariant()};
    }
}
