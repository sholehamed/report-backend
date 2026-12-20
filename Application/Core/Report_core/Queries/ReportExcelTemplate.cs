using System.Xml;
using System.Xml.Linq;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// An optional workbook appearance. PDF settings and fonts do not affect native Excel cells.
public sealed record ReportExcelTemplate(string HeaderColor,string AlternateColor,string FontName,int FontSize,
    int ColumnWidth,int AxisWidth,bool WrapText,bool BandedRows,bool Borders,bool FreezeHeaders,bool AutoFilter,bool ShowTitle,string Title);

public static class ReportExcelTemplateContract
{
    private static bool Color(string? color)=>color is {Length:7}&&color[0]=='#'&&color.Skip(1).All(Uri.IsHexDigit);
    public static ReportExcelTemplate Validate(ReportExcelTemplate value)
    {
        if(!Color(value.HeaderColor)||!Color(value.AlternateColor)||value.FontName is not ("Calibri" or "Arial" or "Tahoma")||
            value.FontSize is <9 or >18||value.ColumnWidth is <12 or >60||value.AxisWidth is <16 or >80||
            value.Title==null||value.Title.Length>160||value.Title.Any(char.IsControl))
            throw new ServiceExeption("تنظیمات قالب Excel معتبر نیست.");
        return value with{HeaderColor=value.HeaderColor.ToLowerInvariant(),AlternateColor=value.AlternateColor.ToLowerInvariant(),Title=value.Title.Trim()};
    }
}

internal static class ReportExcelStyles
{
    private static readonly XNamespace Ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    // Style numbers match legacy Pivot styles. 9 is an optional workbook title.
    internal const int Header=4,Title=9;
    internal static int Body(ReportExcelTemplate settings,int dataRow,bool numeric)
        =>settings.BandedRows&&dataRow%2==0?(numeric?8:2):(numeric?3:1);
    private static string Argb(string color)=>"FF"+color[1..].ToUpperInvariant();
    private static string Ink(string color)
    {
        double Channel(int i){var c=Convert.ToInt32(color.Substring(i,2),16)/255d;return c<=0.04045?c/12.92:Math.Pow((c+0.055)/1.055,2.4);}
        return 0.2126*Channel(1)+0.7152*Channel(3)+0.0722*Channel(5)>0.179?"FF000000":"FFFFFFFF";
    }
    internal static XElement Create(ReportExcelTemplate t)
    {
        XElement E(string name,params object[] children)=>new(Ns+name,children);
        XAttribute A(string name,object value)=>new(name,value);
        XElement Font(bool bold,int size,string color)=>E("font",bold?E("b"):null!,E("sz",A("val",size)),E("color",A("rgb",color)),E("name",A("val",t.FontName)));
        XElement Fill(string color)=>E("fill",E("patternFill",A("patternType","solid"),E("fgColor",A("rgb",color)),E("bgColor",A("indexed",64))));
        XElement Edge(string name,bool thin)=>thin?E(name,A("style","thin"),E("color",A("rgb","FFDCE8E7"))):E(name);
        XElement Border(bool thin)=>E("border",Edge("left",thin),Edge("right",thin),Edge("top",thin),Edge("bottom",thin),E("diagonal"));
        XElement Xf(int font,int fill,string align,bool wrap,int border)
            =>E("xf",A("numFmtId",0),A("fontId",font),A("fillId",fill),A("borderId",border),A("xfId",0),
                A("applyFont",1),A("applyFill",1),A("applyBorder",1),A("applyAlignment",1),
                E("alignment",A("horizontal",align),A("vertical","center"),A("wrapText",wrap?"1":"0")));
        var line=t.Borders?1:0;
        var accent=Argb(t.HeaderColor);
        var stripe=t.BandedRows?Argb(t.AlternateColor):"FFFFFFFF";
        return E("styleSheet",
            E("fonts",A("count",4),Font(false,t.FontSize,"FF163238"),Font(true,t.FontSize,Ink(t.HeaderColor)),Font(true,t.FontSize,"FF163238"),Font(true,t.FontSize+3,Ink(t.HeaderColor))),
            E("fills",A("count",6),E("fill",E("patternFill",A("patternType","none"))),E("fill",E("patternFill",A("patternType","gray125"))),Fill(accent),Fill(stripe),Fill("FFD1E7E4"),Fill(accent)),
            E("borders",A("count",2),Border(false),Border(true)),
            E("cellStyleXfs",A("count",1),E("xf",A("numFmtId",0),A("fontId",0),A("fillId",0),A("borderId",0))),
            E("cellXfs",A("count",10),E("xf",A("numFmtId",0),A("fontId",0),A("fillId",0),A("borderId",0),A("xfId",0)),
                Xf(0,0,"right",t.WrapText,line),Xf(0,3,"right",t.WrapText,line),Xf(0,0,"center",t.WrapText,line),
                Xf(1,2,"center",true,line),Xf(1,2,"center",t.WrapText,line),Xf(1,5,"center",true,line),
                Xf(2,4,"center",t.WrapText,line),Xf(0,3,"center",t.WrapText,line),Xf(3,2,"right",true,0)),
            E("cellStyles",A("count",1),E("cellStyle",A("name","Normal"),A("xfId",0),A("builtinId",0))));
    }
    internal static string ResolveTitle(ReportExcelTemplate t,string reportTitle)=>string.IsNullOrWhiteSpace(t.Title)?reportTitle:t.Title;
}
