using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Xunit;

namespace Report.Engine.Tests;

public sealed class IndependentQueryBrowserPdfProjectionTests
{
    private static IndependentPdfDataset Chunk(int first,int last,int total)
        =>new("داده",new[]{new IndependentPdfColumn(120,"start"),new IndependentPdfColumn(120,"end")},1,
            new[]{new IndependentPdfCell(0,0,1,1,"نام"),new IndependentPdfCell(0,1,1,1,"مقدار")},true,
            Enumerable.Range(first,last-first+1).Select(i=>(IReadOnlyList<string?>)new string?[]{"ردیف "+i,i.ToString()}).ToArray(),
            null,Math.Min(100,total)){Chunk=new(total,first,last,false)};

    [Fact]
    public void FullTableChunksReuseTheOrdinaryPdfDataContractInOrder()
    {
        var projection=new IndependentQueryBrowserPdfProjection("گزارش");
        projection.Add(new("گزارش",new[]{Chunk(1,200,450)}));
        projection.Add(new("گزارش",new[]{Chunk(201,400,450)}));
        projection.Add(new("گزارش",new[]{Chunk(401,450,450)}));
        var guid=Guid.NewGuid();
        var result=projection.Complete(guid,null,null,null);
        Assert.Equal(guid,result.ReportGuid);
        var section=Assert.Single(result.Sections);
        Assert.Equal("گزارش",section.Data.Title);
        Assert.Equal(new[]{"نام","مقدار"},section.Data.Headers);
        Assert.Equal(450,section.Data.Rows.Count);
        Assert.Equal("450",section.Data.Rows[^1][1]);
        Assert.False(section.ChartOnly);
    }

    [Fact]
    public void BrowserPdfProjects45000RowsWithoutTruncation()
    {
        var projection=new IndependentQueryBrowserPdfProjection("گزارش");
        const int rows=45_000;
        for(var first=1;first<=rows;first+=200)
            projection.Add(new("گزارش",new[]{Chunk(first,Math.Min(rows,first+199),rows)}));
        var section=Assert.Single(projection.Complete(Guid.NewGuid(),null,null,null).Sections);
        Assert.Equal(rows,section.Data.Rows.Count);
        Assert.Equal("1",section.Data.Rows[0][1]);
        Assert.Equal("45000",section.Data.Rows[^1][1]);
    }

    [Fact]
    public void BrowserPdfStillRejectsBeyondSharedSafetyBudgetInsteadOfTruncating()
    {
        var projection=new IndependentQueryBrowserPdfProjection("گزارش");
        var limit=ReportExportService.RowLimit("pdf",2);
        for(var first=1;first<=limit;first+=200)
            projection.Add(new("گزارش",new[]{Chunk(first,Math.Min(limit,first+199),limit+1)}));
        Assert.Throws<IndependentQueryPdfLimitException>(()=>projection.Add(new("گزارش",new[]{Chunk(limit+1,limit+1,limit+1)})));
    }

    [Fact]
    public void SummaryUsesAuthorizedFooterValuesRatherThanRecalculating()
    {
        var projection=new IndependentQueryBrowserPdfProjection("گزارش");
        projection.Add(new("گزارش",new[]{Chunk(1,2,2)}));
        var dataset=Chunk(1,2,2) with{
            Rows=Array.Empty<IReadOnlyList<string?>>(),Chunk=new(2,0,0,true),
            Footer=new("dataset",1,new[]{new IndependentPdfSummary(2,Array.Empty<IndependentPdfKey>(),
                new[]{new IndependentPdfCell(0,0,1,1,"جمع کل"),new IndependentPdfCell(0,1,1,1,"3")})})};
        projection.Add(new("گزارش",new[]{dataset}));
        var result=projection.Complete(Guid.NewGuid(),null,null,null);
        Assert.Equal(2,result.Sections.Count);
        Assert.Equal("3",Assert.Single(result.Sections[1].Data.Rows)[3]);
    }
}
