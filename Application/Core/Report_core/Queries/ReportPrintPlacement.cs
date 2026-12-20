using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Coordinates are physical left/top percentages in their own printable band.
// The body is not absolute-positioned: tables and charts retain automatic pagination.
public sealed record ReportPrintBlock(string Kind,int X,int Y,int Width,int Height);
public sealed record ReportPrintPlacement(int HeaderHeightMm,int FooterHeightMm,IReadOnlyList<ReportPrintBlock> Blocks);

public static class ReportPrintPlacementContract
{
    private static readonly string[] Kinds={"title","header","summary","logo","footer","pageNumber"};
    private static bool Footer(string kind)=>kind is "footer" or "pageNumber";
    private static ServiceExeption Denied()=>new("جانمایی عناصر قالب چاپ معتبر نیست یا عناصر روی هم قرار گرفته‌اند.");

    public static void Validate(ReportPrintPlacement value)
    {
        if(value.HeaderHeightMm is <35 or >70||value.FooterHeightMm is <12 or >35||
            value.Blocks==null||value.Blocks.Count!=Kinds.Length)throw Denied();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var block in value.Blocks)
        {
            if(block==null||!Kinds.Contains(block.Kind,StringComparer.Ordinal)||!seen.Add(block.Kind)||
                block.X is <0 or >100||block.Y is <0 or >100||block.Width is <8 or >100||block.Height is <10 or >100||
                block.X+block.Width>100||block.Y+block.Height>100)throw Denied();
        }
        for(var i=0;i<value.Blocks.Count;i++)
        for(var j=i+1;j<value.Blocks.Count;j++)
        {
            var a=value.Blocks[i];var b=value.Blocks[j];
            if(Footer(a.Kind)==Footer(b.Kind)&&a.X<b.X+b.Width&&b.X<a.X+a.Width&&a.Y<b.Y+b.Height&&b.Y<a.Y+a.Height)
                throw Denied();
        }
    }
}
