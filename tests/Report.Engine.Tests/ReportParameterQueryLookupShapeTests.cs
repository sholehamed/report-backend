using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportParameterQueryLookupShapeTests
{
    [Fact]
    public void RequiresPinnedIdentityAndDistinctBoundedOrdinals()
    {
        var source=new ReportParameterQuerySource(Guid.NewGuid(),Guid.NewGuid(),1,"integer",2);
        Assert.True(ReportParameterQueryLookupShape.Valid(source));
        Assert.True(ReportParameterQueryLookupShape.Valid(source with{DisplayOrdinal=null,Type="identifier",ValueOrdinal=256}));
        Assert.True(ReportParameterQueryLookupShape.Valid(source with{Type="date"}));
        Assert.True(ReportParameterQueryLookupShape.Valid(source with{Type="boolean"}));
        Assert.True(ReportParameterQueryLookupShape.Valid(source with{Type="decimal"}));
        Assert.True(ReportParameterQueryLookupShape.Valid(source with{Type="datetime"}));
        Assert.False(ReportParameterQueryLookupShape.Valid(null));
        Assert.False(ReportParameterQueryLookupShape.Valid(source with{QueryGuid=Guid.Empty}));
        Assert.False(ReportParameterQueryLookupShape.Valid(source with{RevisionGuid=Guid.Empty}));
        Assert.False(ReportParameterQueryLookupShape.Valid(source with{ValueOrdinal=0}));
        Assert.False(ReportParameterQueryLookupShape.Valid(source with{ValueOrdinal=257}));
        Assert.False(ReportParameterQueryLookupShape.Valid(source with{DisplayOrdinal=0}));
        Assert.False(ReportParameterQueryLookupShape.Valid(source with{DisplayOrdinal=257}));
        Assert.False(ReportParameterQueryLookupShape.Valid(source with{DisplayOrdinal=1}));
        Assert.True(ReportParameterQueryLookupShape.Valid(source with{Type="text"}));
        Assert.False(ReportParameterQueryLookupShape.Valid(source with{Type="unsupported"}));
    }
}
