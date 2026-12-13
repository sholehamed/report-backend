using System.Text.Json;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class CustomQueryProjectionTests
{
    private static CustomQueryDraft Draft(string sql)=>new(1,Guid.NewGuid(),"گزارش",sql,Array.Empty<CustomQueryParameter>());

    [Fact]
    public void ReadsOnlyOuterColumnsAndConservativeHints()
    {
        var result=CustomQueryDraftAnalyzer.Analyze(Draft("""
            WITH c AS (SELECT Id, Name FROM dbo.Labs)
            SELECT c.Id, c.Name AS Caption, CAST(1 AS decimal(10,2)) AS Total,
              N'نمونه' AS [Title], (SELECT MAX(Id) FROM dbo.Other) AS Nested
            FROM c
            """));
        Assert.True(result.StructurallyValid);
        var inspection=Assert.IsType<CustomQueryOutputInspection>(result.OutputInspection);
        Assert.True(inspection.Complete);Assert.False(inspection.MetadataVerified);
        Assert.Equal(new[]{"Id","Caption","Total","Title","Nested"},inspection.Columns.Select(c=>c.Name));
        Assert.Equal(new[]{1,2,3,4,5},inspection.Columns.Select(c=>c.Ordinal));
        Assert.Equal(new[]{"unknown","unknown","number","text","unknown"},inspection.Columns.Select(c=>c.TypeHint));
        Assert.False(result.ExecutionAllowed);
    }

    [Fact]
    public void UsesFirstSetBranchNamesWithoutGuessingTypes()
    {
        var inspection=CustomQueryDraftAnalyzer.Analyze(Draft("SELECT 1 AS [Code], N'x' AS Caption UNION ALL SELECT 2, N'y'")).OutputInspection!;
        Assert.True(inspection.Complete);
        Assert.Equal(new[]{"Code","Caption"},inspection.Columns.Select(c=>c.Name));
        Assert.All(inspection.Columns,c=>Assert.Equal("unknown",c.TypeHint));
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Labs","output_wildcard")]
    [InlineData("SELECT l.* FROM dbo.Labs l","output_wildcard")]
    [InlineData("SELECT COUNT(*) FROM dbo.Labs","output_name_required")]
    [InlineData("SELECT Id, Id AS id FROM dbo.Labs","output_duplicate_name")]
    [InlineData("SELECT 1 AS A UNION ALL SELECT 1,2","output_width_mismatch")]
    [InlineData("SELECT Id FROM dbo.Labs FOR JSON PATH","output_non_tabular")]
    public void IncompleteInspectionDoesNotPretendToKnowColumns(string sql,string code)
    {
        var analysis=CustomQueryDraftAnalyzer.Analyze(Draft(sql));
        Assert.True(analysis.StructurallyValid);Assert.False(analysis.ExecutionAllowed);
        var inspection=analysis.OutputInspection!;
        Assert.False(inspection.Complete);Assert.False(inspection.MetadataVerified);
        Assert.Empty(inspection.Columns);Assert.Contains(inspection.Diagnostics,d=>d.Code==code);
    }

    [Fact]
    public void LabelsMustMatchExplicitOutputAndOldDraftsRemainReadable()
    {
        var old=Draft("SELECT Id, COUNT(*) AS Total FROM dbo.Labs GROUP BY Id");
        Assert.True(CustomQueryDraftAnalyzer.Analyze(old).StructurallyValid);
        var valid=old with{OutputLabels=new[]{new CustomQueryOutputLabel(2,"Total","تعداد")}};
        Assert.True(CustomQueryDraftAnalyzer.Analyze(valid).StructurallyValid);
        foreach(var invalid in new[]{
            valid with{Sql="SELECT Id, COUNT(*) AS Changed FROM dbo.Labs GROUP BY Id"},
            valid with{Sql="SELECT * FROM dbo.Labs"},
            valid with{OutputLabels=new[]{new CustomQueryOutputLabel(2,"Total"," ")}},
            valid with{OutputLabels=new[]{new CustomQueryOutputLabel(2,"Total","عنوان"),new CustomQueryOutputLabel(2,"Total","تکراری")}},
            valid with{OutputLabels=new[]{new CustomQueryOutputLabel(3,"Total","تعداد")}}
        }) Assert.Contains(CustomQueryDraftAnalyzer.Analyze(invalid).Diagnostics,d=>d.Code=="invalid_output_labels");
        var restored=JsonSerializer.Deserialize<CustomQueryDraft>(JsonSerializer.Serialize(valid))!;
        Assert.Equal(valid.OutputLabels!.Single(),restored.OutputLabels!.Single());
        var legacy=JsonSerializer.Deserialize<CustomQueryDraft>(
            JsonSerializer.Serialize(new{old.ContractVersion,old.CatalogGuid,old.Title,old.Sql,old.Parameters}))!;
        Assert.Null(legacy.OutputLabels);
        Assert.True(CustomQueryDraftAnalyzer.Analyze(legacy).StructurallyValid);
    }
}
