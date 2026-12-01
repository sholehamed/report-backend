using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Xunit;
namespace Report.Engine.Tests;
public class PermissionDeltaTests
{
    [Fact]
    public void DeduplicatesAndRejectsConflicts()
    {
        var role=Guid.NewGuid();var catalog=Guid.NewGuid();var f=Guid.NewGuid();
        var result=PermissionDelta.Validate(role,catalog,new[]{f,f},Array.Empty<Guid>());
        Assert.Single(result.Grant);
        Assert.Throws<ServiceExeption>(()=>PermissionDelta.Validate(role,catalog,new[]{f},new[]{f}));
        Assert.Throws<ServiceExeption>(()=>PermissionDelta.Validate(Guid.Empty,catalog,new[]{f},Array.Empty<Guid>()));
    }
    [Fact]
    public void RejectsFieldOutsideCatalog()
    {
        var f=Guid.NewGuid();var other=Guid.NewGuid();
        PermissionDelta.ValidateScope(new[]{f},new[]{f,other});
        Assert.Throws<ServiceExeption>(()=>PermissionDelta.ValidateScope(new[]{f,other},new[]{f}));
    }
}
