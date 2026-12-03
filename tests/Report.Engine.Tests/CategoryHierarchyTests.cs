using Application.Common.Exceptions;
using Application.Core.ReportCategory_core.Commands;
using Xunit;

namespace Report.Engine.Tests;
public class CategoryHierarchyTests
{
    [Fact]
    public void RejectsSelfDescendantAndMissingParent()
    {
        var root=Guid.NewGuid(); var child=Guid.NewGuid();
        var parents=new Dictionary<Guid,Guid?>{{root,null},{child,root}};
        CategoryHierarchy.Validate(null,child,parents);
        CategoryHierarchy.Validate(child,root,parents);
        CategoryHierarchy.Validate(root,null,parents);
        Assert.Throws<ServiceExeption>(()=>CategoryHierarchy.Validate(root,root,parents));
        Assert.Throws<ServiceExeption>(()=>CategoryHierarchy.Validate(root,child,parents));
        Assert.Throws<ServiceExeption>(()=>CategoryHierarchy.Validate(null,Guid.NewGuid(),parents));
    }
}
