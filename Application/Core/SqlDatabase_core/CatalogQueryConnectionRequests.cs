namespace Application.Core.SqlDatabase_core;

// Credentials are input-only. This DTO is never returned, projected or logged.
public sealed record CatalogConnectionInput(string Server,int? Port,string Username,string? Password,
    bool TrustServerCertificate=false,Guid? ExpectedVersion=null)
{
    public override string ToString()=>nameof(CatalogConnectionInput);
}
public sealed record CatalogConnectionAccess(bool Enabled,bool CanManage,bool DevelopmentTrustAllowed);
public sealed record CatalogConnectionSettings(Guid CatalogGuid,string DatabaseName,string Mode,
    string? Server,int? Port,string? Username,bool TrustServerCertificate,Guid? Version,string? DataSource=null);
public sealed record CatalogConnectionTestResult(bool Success);

public interface ICatalogConnectionAdministration
{
    CatalogConnectionAccess Access();
    Task<CatalogConnectionSettings> Read(Guid catalog,CancellationToken ct);
    Task<CatalogConnectionTestResult> Test(Guid catalog,CatalogConnectionInput input,CancellationToken ct);
    Task<CatalogConnectionSettings> Save(Guid catalog,CatalogConnectionInput input,CancellationToken ct);
}

public sealed record CatalogConnectionAccessQuery():IRequest<CatalogConnectionAccess>,ISensitiveRequest;
public sealed record CatalogConnectionReadQuery(Guid CatalogGuid):IRequest<CatalogConnectionSettings>,ISensitiveRequest;
public sealed record CatalogConnectionTestCommand(Guid CatalogGuid,CatalogConnectionInput Input):IRequest<CatalogConnectionTestResult>,ISensitiveRequest;
public sealed record CatalogConnectionSaveCommand(Guid CatalogGuid,CatalogConnectionInput Input):IRequest<CatalogConnectionSettings>,ISensitiveRequest;

public sealed class CatalogConnectionHandler(ICatalogConnectionAdministration service):
    IRequestHandler<CatalogConnectionAccessQuery,CatalogConnectionAccess>,
    IRequestHandler<CatalogConnectionReadQuery,CatalogConnectionSettings>,
    IRequestHandler<CatalogConnectionTestCommand,CatalogConnectionTestResult>,
    IRequestHandler<CatalogConnectionSaveCommand,CatalogConnectionSettings>
{
    public Task<CatalogConnectionAccess> Handle(CatalogConnectionAccessQuery request,CancellationToken ct)
        =>Task.FromResult(service.Access());
    public Task<CatalogConnectionSettings> Handle(CatalogConnectionReadQuery request,CancellationToken ct)
        =>service.Read(request.CatalogGuid,ct);
    public Task<CatalogConnectionTestResult> Handle(CatalogConnectionTestCommand request,CancellationToken ct)
        =>service.Test(request.CatalogGuid,request.Input,ct);
    public Task<CatalogConnectionSettings> Handle(CatalogConnectionSaveCommand request,CancellationToken ct)
        =>service.Save(request.CatalogGuid,request.Input,ct);
}
