using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class LookupViewProjectionTests
{
    [Fact]
    public void AcceptsOnlyDirectNamedColumnsFromOneSchemaBoundSource()
    {
        var proof=LookupViewProjection.Parse("CREATE VIEW [dbo].[Options] WITH SCHEMABINDING AS SELECT [Id], OrgLocationGUID, IsDeleted FROM dbo.BaseRows;","dbo","Options");
        Assert.Equal("dbo",proof.BaseSchema);
        Assert.Equal("BaseRows",proof.BaseName);
        Assert.Equal(new[]{"Id","OrgLocationGUID","IsDeleted"},proof.Columns);
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.Options AS SELECT Id FROM dbo.BaseRows")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT * FROM dbo.BaseRows")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT Id AS Fake FROM dbo.BaseRows")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT Id, Id FROM dbo.BaseRows")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT COUNT(Id) FROM dbo.BaseRows")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT Id FROM dbo.BaseRows WHERE Id=1")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT Id FROM dbo.BaseRows UNION ALL SELECT Id FROM dbo.OtherRows")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT Id FROM dbo.BaseRows JOIN dbo.OtherRows ON 1=1")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT Id FROM OtherDb.dbo.BaseRows")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT Id FROM dbo.Options")]
    [InlineData("CREATE VIEW dbo.Other WITH SCHEMABINDING AS SELECT Id FROM dbo.BaseRows")]
    [InlineData("CREATE VIEW dbo.Options WITH SCHEMABINDING AS SELECT Id FROM dbo.BaseRows; SELECT 1")]
    public void RejectsUnprovenDefinitions(string sql)
        =>Assert.Throws<ServiceExeption>(()=>LookupViewProjection.Parse(sql,"dbo","Options"));
}
