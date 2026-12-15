using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Application.Repository;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentExportExecutionScopeTests
{
    private static IndependentExportOwner Owner()=>new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
    private sealed class Authority:IIndependentExportIdentityAuthority
    {
        public IndependentExportOwner? Current{get;set;}
        public List<IndependentExportAccessOperation> Operations{get;}=new();
        public Task<IndependentExportOwner?> ResolveCurrent(IndependentExportOwner requested,
            IndependentExportAccessOperation operation,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();Operations.Add(operation);return Task.FromResult(Current);
        }
    }
    private sealed class Accessor:IHttpContextAccessor
    {
        public HttpContext? HttpContext{get;set;}
    }
    private sealed class EnvironmentStub:IHostEnvironment
    {
        public string EnvironmentName{get;set;}="Production";
        public string ApplicationName{get;set;}="Report.Tests";
        public string ContentRootPath{get;set;}="";
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
    }

    [Fact]
    public async Task ScopeRequiresExactCurrentMembershipAndRechecksEveryOperation()
    {
        var owner=Owner();var authority=new Authority();
        await Assert.ThrowsAsync<ServiceExeption>(()=>IndependentExportExecutionScope.Open(owner,authority,IndependentExportAccessOperation.Execute));
        authority.Current=owner with{Role=Guid.NewGuid()};
        await Assert.ThrowsAsync<ServiceExeption>(()=>IndependentExportExecutionScope.Open(owner,authority,IndependentExportAccessOperation.Execute));
        authority.Current=owner;
        using var scope=await IndependentExportExecutionScope.Open(owner,authority,IndependentExportAccessOperation.Execute);
        Assert.Equal(owner,scope.Owner);
        await scope.RequireCurrent(owner,IndependentExportAccessOperation.Publish);
        await scope.RequireCurrent(owner,IndependentExportAccessOperation.Download);
        Assert.Equal(new[]{IndependentExportAccessOperation.Execute,IndependentExportAccessOperation.Execute,
            IndependentExportAccessOperation.Execute,IndependentExportAccessOperation.Publish,IndependentExportAccessOperation.Download},authority.Operations);
        await Assert.ThrowsAsync<ServiceExeption>(()=>scope.RequireCurrent(owner with{User=Guid.NewGuid()},IndependentExportAccessOperation.Download));
        authority.Current=null;
        await Assert.ThrowsAsync<ServiceExeption>(()=>scope.RequireCurrent(owner,IndependentExportAccessOperation.Publish));
        authority.Current=owner;
        scope.Dispose();
        Assert.Throws<ServiceExeption>(()=>{_=scope.Owner;});
        await Assert.ThrowsAsync<ServiceExeption>(()=>scope.RequireCurrent(owner,IndependentExportAccessOperation.Execute));
    }

    [Fact]
    public async Task ExternalServiceUsesOnlyTheExplicitScopeAndNeverFallsBackToHttp()
    {
        var owner=Owner();var authority=new Authority{Current=owner};
        using var scope=await IndependentExportExecutionScope.Open(owner,authority,IndependentExportAccessOperation.Execute);
        using var another=await IndependentExportExecutionScope.Open(owner,authority,IndependentExportAccessOperation.Execute);
        var config=new ConfigurationBuilder().Build();
        var accessor=new Accessor();var environment=new EnvironmentStub();
        var external=new ExternalService(accessor,environment,config,scope);
        external.RequireExportScope(scope);
        Assert.Equal(owner.Role,external.GetCurrentRoleGuid());
        Assert.Equal(owner.Organization,await external.GetCurrentOrgLocation());
        Assert.Throws<ServiceExeption>(()=>external.RequireExportScope(another));
        accessor.HttpContext=new DefaultHttpContext();
        Assert.Throws<ServiceExeption>(()=>external.GetCurrentRoleGuid());
        await Assert.ThrowsAsync<ServiceExeption>(async()=>await external.GetCurrentOrgLocation());
        accessor.HttpContext=null;
        scope.Dispose();
        Assert.Throws<ServiceExeption>(()=>external.GetCurrentRoleGuid());
        var normal=new ExternalService(accessor,environment,config);
        Assert.Throws<ServiceExeption>(()=>normal.GetCurrentRoleGuid());
    }

    [Fact]
    public async Task AccessFailsBeforeOpeningMetadataWhenDisabledOrMembershipRevoked()
    {
        var owner=Owner();var authority=new Authority{Current=owner};
        using var scope=await IndependentExportExecutionScope.Open(owner,authority,IndependentExportAccessOperation.Execute);
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Jobs:Renderer:Enabled"]="true",
            ["ReportExport:Jobs:Storage:Enabled"]="true",
            ["ReportExport:Jobs:Spool:Enabled"]="true",
            ["Report:EnableIndependentStreaming"]="true",
            ["Report:EnableIndependentLayoutExport"]="true",
            ["Report:EnableIndependentTableLayouts"]="true",
            ["Report:EnableTableFooterDatasetTotals"]="true",
            ["ReportExport:Jobs:StreamingCsv:Enabled"]="true"
        }).Build();
        var external=new ExternalService(new Accessor(),new EnvironmentStub(),config,scope);
        // Missing metadata dependencies are intentional: denied requests must
        // never reach them. Successful scoped SQL revalidation is a separate fixture.
        var access=new IndependentExportCurrentAccess(scope,external,null!,null!,null!,config);
        var request=IndependentExportJobRequest.Freeze(owner,Guid.NewGuid(),null,new string('a',64),"csv",Guid.NewGuid(),null);
        await Assert.ThrowsAsync<ServiceExeption>(()=>access.RequireCurrent(request,IndependentExportAccessOperation.Execute));
        Assert.Single(authority.Operations);
        config["ReportExport:Jobs:Enabled"]="true";
        authority.Current=null;
        foreach(var operation in Enum.GetValues<IndependentExportAccessOperation>())
            await Assert.ThrowsAsync<ServiceExeption>(()=>access.RequireCurrent(request,operation));
        Assert.Equal(4,authority.Operations.Count);
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>access.RequireCurrent(request,IndependentExportAccessOperation.Download,cancelled.Token));
        Assert.Equal(4,authority.Operations.Count);
    }
}
