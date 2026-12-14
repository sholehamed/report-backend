using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportTableLayoutContractTests
{
    private static CustomQueryVerifiedColumn Field(int ordinal)
        =>new(ordinal,"ستون "+ordinal,56,"int",4,10,0,false);
    private static IndependentDatasetSchema Schema(int count=4)
        =>new(Guid.NewGuid(),Enumerable.Range(1,count).Select(Field).ToArray());
    private static TableLayoutColumn Column(CustomQueryVerifiedColumn field)
        =>new(Guid.NewGuid(),TableLayoutField.From(field),120,"start");
    private static TableHeaderNode Leaf(TableLayoutColumn column,string label="عنوان")
        =>new(Guid.NewGuid(),label,column.ColumnGuid,Array.Empty<TableHeaderNode>());
    private static TableHeaderNode Group(string label,params TableHeaderNode[] children)
        =>new(Guid.NewGuid(),label,null,children);
    private static ReportTableLayout Layout(IndependentDatasetSchema schema,TableLayoutColumn[] cols,params TableHeaderNode[] headers)
        =>new(1,Guid.NewGuid(),schema.DatasetGuid,cols,headers,true);

    private static void AssertTiled(CompiledTableLayout result)
    {
        var grid=new int[result.HeaderRows,result.Layout.Columns.Count];
        foreach(var cell in result.HeaderCells)
        {
            Assert.InRange(cell.Row,0,result.HeaderRows-1);
            Assert.InRange(cell.Column,0,result.Layout.Columns.Count-1);
            Assert.InRange(cell.RowSpan,1,result.HeaderRows-cell.Row);
            Assert.InRange(cell.ColSpan,1,result.Layout.Columns.Count-cell.Column);
            for(var row=cell.Row;row<cell.Row+cell.RowSpan;row++)
            for(var col=cell.Column;col<cell.Column+cell.ColSpan;col++)
                grid[row,col]++;
        }
        foreach(var n in grid)Assert.Equal(1,n);
        Assert.Equal(result.Layout.Columns.Select(c=>c.ColumnGuid),
            result.HeaderCells.Where(c=>c.ColumnGuid.HasValue).OrderBy(c=>c.Column).Select(c=>c.ColumnGuid!.Value));
    }

    [Fact]
    public void FlatHeaderIsOneRowWithStableLogicalColumnOrder()
    {
        var schema=Schema();
        var cols=schema.Columns.Select(Column).Reverse().ToArray();
        var result=ReportTableLayoutContract.Compile(Layout(schema,cols,cols.Select(c=>Leaf(c)).ToArray()),schema);
        Assert.Equal(1,result.HeaderRows);
        Assert.Equal(new[]{4,3,2,1},result.Layout.Columns.Select(c=>c.Field.Ordinal));
        Assert.All(result.HeaderCells,c=>{Assert.Equal(1,c.RowSpan);Assert.Equal(1,c.ColSpan);});
        Assert.True(result.Layout.RepeatHeader);
        AssertTiled(result);
    }

    [Fact]
    public void NestedGroupsDeriveHorizontalAndVerticalMergesWithoutOverlaps()
    {
        var schema=Schema();
        var cols=schema.Columns.Select(Column).ToArray();
        var first=Leaf(cols[0],"پروژه");
        var second=Leaf(cols[1],"کل");
        var third=Leaf(cols[2],"مغایر");
        var fourth=Leaf(cols[3],"درصد");
        var inner=Group("نتایج",third,fourth);
        var outer=Group("آمار",second,inner);
        var result=ReportTableLayoutContract.Compile(Layout(schema,cols,first,outer),schema);
        Assert.Equal(3,result.HeaderRows);
        TableHeaderCell Cell(TableHeaderNode node)=>Assert.Single(result.HeaderCells.Where(c=>c.HeaderGuid==node.HeaderGuid));
        Assert.Equal((0,0,3,1),(Cell(first).Row,Cell(first).Column,Cell(first).RowSpan,Cell(first).ColSpan));
        Assert.Equal((0,1,1,3),(Cell(outer).Row,Cell(outer).Column,Cell(outer).RowSpan,Cell(outer).ColSpan));
        Assert.Equal((1,1,2,1),(Cell(second).Row,Cell(second).Column,Cell(second).RowSpan,Cell(second).ColSpan));
        Assert.Equal((1,2,1,2),(Cell(inner).Row,Cell(inner).Column,Cell(inner).RowSpan,Cell(inner).ColSpan));
        Assert.Equal((2,3,1,1),(Cell(fourth).Row,Cell(fourth).Column,Cell(fourth).RowSpan,Cell(fourth).ColSpan));
        AssertTiled(result);
    }

    [Fact]
    public void FrozenDefinitionDoesNotRetainMutableLists()
    {
        var schema=Schema(2);
        var cols=schema.Columns.Select(Column).ToArray();
        var children=new List<TableHeaderNode>{Leaf(cols[0],"  اول  "),Leaf(cols[1])};
        var roots=new[]{new TableHeaderNode(Guid.NewGuid(),"  گروه  ",null,children)};
        var layout=Layout(schema,cols,roots);
        var result=ReportTableLayoutContract.Compile(layout,schema);
        var firstId=cols[0].ColumnGuid;
        cols[0]=Column(schema.Columns[0]);
        children.Clear();roots[0]=Leaf(cols[0]);
        Assert.Equal(firstId,result.Layout.Columns[0].ColumnGuid);
        Assert.Equal("گروه",result.Layout.Headers[0].Label);
        Assert.Equal("اول",result.Layout.Headers[0].Children[0].Label);
        Assert.Throws<NotSupportedException>(()=>((IList<TableHeaderNode>)result.Layout.Headers[0].Children).Clear());
        AssertTiled(result);
    }

    [Fact]
    public void SupportsExplicitRepeatedFieldWithDistinctLayoutIdentities()
    {
        var schema=Schema(1);
        var cols=new[]{Column(schema.Columns[0]),Column(schema.Columns[0])};
        cols[1]=cols[1] with{Width=240,Alignment="end"};
        var result=ReportTableLayoutContract.Compile(Layout(schema,cols,Group("مقایسه",Leaf(cols[0]),Leaf(cols[1]))),schema);
        Assert.All(result.Layout.Columns,c=>Assert.Equal(1,c.Field.Ordinal));
        Assert.Equal(240,result.Layout.Columns[1].Width);
        Assert.Equal("end",result.Layout.Columns[1].Alignment);
        AssertTiled(result);
    }

    [Fact]
    public void RejectsWrongDatasetAndVerifiedSchemaDrift()
    {
        var schema=Schema(1);
        var col=Column(schema.Columns[0]);
        var layout=Layout(schema,new[]{col},Leaf(col));
        var original=schema.Columns[0];
        foreach(var changed in new[]{
            original with{SqlType=127},original with{MaxLength=8},original with{Precision=11},
            original with{Scale=1},original with{Nullable=true},original with{Ordinal=2}
        })
            Assert.Throws<ServiceExeption>(()=>ReportTableLayoutContract.Compile(layout,schema with{Columns=new[]{changed}}));
        Assert.Throws<ServiceExeption>(()=>ReportTableLayoutContract.Compile(layout,schema with{DatasetGuid=Guid.NewGuid()}));
        Assert.Throws<ServiceExeption>(()=>ReportTableLayoutContract.Compile(layout,schema with{Columns=Array.Empty<CustomQueryVerifiedColumn>()}));
        // Labels are presentation, not binding keys.
        AssertTiled(ReportTableLayoutContract.Compile(layout,schema with{Columns=new[]{original with{Label="عنوان جدید"}}}));
    }

    [Fact]
    public void RejectsInvalidColumnAndHeaderShapes()
    {
        var schema=Schema(2);
        var cols=schema.Columns.Select(Column).ToArray();
        var a=Leaf(cols[0]);var b=Leaf(cols[1]);
        var layout=Layout(schema,cols,a,b);
        foreach(var bad in new[]{
            layout with{ContractVersion=2},layout with{TableGuid=Guid.Empty},layout with{DatasetGuid=Guid.Empty},
            layout with{Columns=Array.Empty<TableLayoutColumn>()},layout with{Columns=null!},
            layout with{Columns=new[]{cols[0],cols[0]}},
            layout with{Columns=new[]{cols[0] with{ColumnGuid=Guid.Empty},cols[1]}},
            layout with{Columns=new[]{cols[0] with{Width=23},cols[1]}},
            layout with{Columns=new[]{cols[0] with{Width=1201},cols[1]}},
            layout with{Columns=new[]{cols[0] with{Alignment="left"},cols[1]}},
            layout with{Columns=new[]{cols[0] with{Field=cols[0].Field with{Ordinal=3}},cols[1]}},
            layout with{Headers=new[]{b,a}},layout with{Headers=new[]{a,a}},layout with{Headers=new[]{a}},
            layout with{Headers=new[]{a,b with{HeaderGuid=a.HeaderGuid}}},
            layout with{Headers=new[]{a with{ColumnGuid=Guid.NewGuid()},b}},
            layout with{Headers=new[]{a with{Children=new[]{b}},b}},
            layout with{Headers=new[]{Group("تک عضو",a),b}},
            layout with{Headers=new[]{a with{ColumnGuid=null},b}},
            layout with{Headers=new[]{a with{HeaderGuid=Guid.Empty},b}},
            layout with{Headers=new[]{a with{Label=" "},b}},
            layout with{Headers=new[]{a with{Label="bad\nlabel"},b}},
            layout with{Headers=new[]{a with{Label=new string('x',257)},b}},
            layout with{Headers=new[]{a with{Children=null!},b}},
            layout with{Headers=new[]{a,null!}},
            layout with{Headers=null!}
        })Assert.Throws<ServiceExeption>(()=>ReportTableLayoutContract.Compile(bad,schema));
    }

    [Fact]
    public void RejectsCyclesAndExcessiveDepthButAcceptsMaximumDepth()
    {
        var schema=Schema(9);
        var cols=schema.Columns.Select(Column).ToArray();
        var cycleChildren=new List<TableHeaderNode>();
        var cycle=new TableHeaderNode(Guid.NewGuid(),"cycle",null,cycleChildren);
        cycleChildren.Add(cycle);cycleChildren.Add(Leaf(cols[0]));
        Assert.Throws<ServiceExeption>(()=>ReportTableLayoutContract.Compile(Layout(schema,cols,cycle),schema));
        TableHeaderNode Chain(int index,int last)=>index==last?Leaf(cols[index]):Group("گروه",Leaf(cols[index]),Chain(index+1,last));
        // Seven groups followed by the last leaf occupy eight rows.
        var eight=ReportTableLayoutContract.Compile(Layout(schema,cols.Take(8).ToArray(),Chain(0,7)),schema);
        Assert.Equal(8,eight.HeaderRows);AssertTiled(eight);
        Assert.Throws<ServiceExeption>(()=>ReportTableLayoutContract.Compile(Layout(schema,cols,Chain(0,8)),schema));
    }

    [Fact]
    public void Accepts64ColumnsAndRejects65()
    {
        var schema=Schema(64);
        var cols=schema.Columns.Select(Column).ToArray();
        AssertTiled(ReportTableLayoutContract.Compile(Layout(schema,cols,cols.Select(c=>Leaf(c)).ToArray()),schema));
        var extra=cols.Append(Column(schema.Columns[0])).ToArray();
        Assert.Throws<ServiceExeption>(()=>ReportTableLayoutContract.Compile(Layout(schema,extra,extra.Select(c=>Leaf(c)).ToArray()),schema));
    }
}
