using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// A projected ordinal is meaningful only in the immutable, server-authorized dataset occurrence.
// The expected shape is a drift check, not an authorization token or a physical database field name.
public sealed record TableLayoutField(int Ordinal,int SqlType,short MaxLength,byte Precision,byte Scale,bool Nullable)
{
    public static TableLayoutField From(CustomQueryVerifiedColumn c)
        =>new(c.Ordinal,c.SqlType,c.MaxLength,c.Precision,c.Scale,c.Nullable);
}
public sealed record TableLayoutColumn(Guid ColumnGuid,TableLayoutField Field,int Width,string Alignment);
public sealed record TableHeaderNode(Guid HeaderGuid,string Label,Guid? ColumnGuid,IReadOnlyList<TableHeaderNode> Children);
public sealed record ReportTableLayout(int ContractVersion,Guid TableGuid,Guid DatasetGuid,
    IReadOnlyList<TableLayoutColumn> Columns,IReadOnlyList<TableHeaderNode> Headers,bool RepeatHeader);

// Coordinates are logical, zero-based; the renderer applies RTL without reversing the definition.
// Only the compiler derives spans; arbitrary rectangles are never accepted as input.
public sealed record TableHeaderCell(Guid HeaderGuid,string Label,Guid? ColumnGuid,int Row,int Column,int RowSpan,int ColSpan);
public sealed record CompiledTableLayout(ReportTableLayout Layout,int HeaderRows,IReadOnlyList<TableHeaderCell> HeaderCells);

public static class ReportTableLayoutContract
{
    public const int Version=1;
    public const int MaxColumns=64;
    public const int MaxHeaderRows=8;
    public const int MaxHeaderNodes=512;
    public const int MinWidth=24;
    public const int MaxWidth=1200;

    private static ServiceExeption Denied()=>new("ساختار جدول یا سربرگ گزارش معتبر نیست یا با مجموعه داده سازگار نیست.");

    // No DB access or permission decisions here. The caller must independently resolve the
    // pinned report/dataset identity and revalidate the authorized projected schema before use.
    public static CompiledTableLayout Compile(ReportTableLayout layout,IndependentDatasetSchema verifiedSchema)
    {
        if(layout==null||layout.ContractVersion!=Version||layout.TableGuid==Guid.Empty||layout.DatasetGuid==Guid.Empty||
            verifiedSchema==null||verifiedSchema.DatasetGuid!=layout.DatasetGuid||
            verifiedSchema.Columns==null||verifiedSchema.Columns.Count is <1 or >MaxColumns||
            layout.Columns==null||layout.Columns.Count is <1 or >MaxColumns||
            layout.Headers==null||layout.Headers.Count<1||layout.Headers.Count>layout.Columns.Count)throw Denied();

        var schema=verifiedSchema.Columns.ToArray();
        for(var i=0;i<schema.Length;i++)
            if(schema[i]==null||schema[i].Ordinal!=i+1||string.IsNullOrWhiteSpace(schema[i].Label))throw Denied();

        var columns=new List<TableLayoutColumn>(layout.Columns.Count);
        var columnIds=new HashSet<Guid>();
        foreach(var col in layout.Columns)
        {
            if(col==null||col.ColumnGuid==Guid.Empty||!columnIds.Add(col.ColumnGuid)||
                col.Width is <MinWidth or >MaxWidth||col.Alignment is not ("start" or "center" or "end")||
                col.Field==null||col.Field.Ordinal<1||col.Field.Ordinal>schema.Length||
                col.Field!=TableLayoutField.From(schema[col.Field.Ordinal-1]))throw Denied();
            columns.Add(col);
        }

        var headerIds=new HashSet<Guid>();
        var spans=new Dictionary<Guid,(int Start,int Count,int Row)>();
        var leafIndex=0;
        var depth=0;
        TableHeaderNode Visit(TableHeaderNode node,int row)
        {
            if(node==null||row>=MaxHeaderRows||headerIds.Count>=MaxHeaderNodes||
                node.HeaderGuid==Guid.Empty||!headerIds.Add(node.HeaderGuid)||
                string.IsNullOrWhiteSpace(node.Label)||node.Label.Any(char.IsControl)||
                node.Children==null||node.Children.Count>columns.Count)throw Denied();
            var label=node.Label.Trim();
            if(label.Length>256)throw Denied();
            var start=leafIndex;
            depth=Math.Max(depth,row+1);
            if(node.ColumnGuid.HasValue)
            {
                if(node.Children.Count!=0||leafIndex>=columns.Count||
                    columns[leafIndex].ColumnGuid!=node.ColumnGuid.Value)throw Denied();
                leafIndex++;
                spans.Add(node.HeaderGuid,(start,1,row));
                return node with{Label=label,Children=Array.AsReadOnly(Array.Empty<TableHeaderNode>())};
            }
            if(node.Children.Count<2)throw Denied();
            var children=new List<TableHeaderNode>(node.Children.Count);
            foreach(var child in node.Children)children.Add(Visit(child,row+1));
            spans.Add(node.HeaderGuid,(start,leafIndex-start,row));
            return node with{Label=label,Children=children.AsReadOnly()};
        }
        var headers=new List<TableHeaderNode>(layout.Headers.Count);
        foreach(var node in layout.Headers)headers.Add(Visit(node,0));
        if(leafIndex!=columns.Count)throw Denied();

        // DFS guarantees contiguous, disjoint column ranges. Short branches fill the remaining
        // header rows vertically, while groups occupy exactly one row. Every grid slot is covered.
        var cells=new List<TableHeaderCell>(headerIds.Count);
        void Emit(TableHeaderNode node)
        {
            var (start,count,row)=spans[node.HeaderGuid];
            cells.Add(new(node.HeaderGuid,node.Label,node.ColumnGuid,row,start,node.ColumnGuid.HasValue?depth-row:1,count));
            foreach(var child in node.Children)Emit(child);
        }
        foreach(var node in headers)Emit(node);
        var frozen=layout with{Columns=columns.AsReadOnly(),Headers=headers.AsReadOnly()};
        return new(frozen,depth,Array.AsReadOnly(cells.OrderBy(c=>c.Row).ThenBy(c=>c.Column).ToArray()));
    }
}
