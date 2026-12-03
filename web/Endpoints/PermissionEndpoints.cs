using Application.Core.Permission_core;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Web.Endpoints;

public sealed class Permission : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        // Same gateway authorization model as existing report metadata administration.
        app.MapGroup(this)
            .MapGet(GetScope,"Scope/{roleGuid:guid}/{sqlDatabaseGuid:guid}")
            .MapPut(ChangeScope,"Scope");
    }
    public async Task<Ok<PermissionScopeDto>> GetScope(ISender sender,Guid roleGuid,Guid sqlDatabaseGuid,CancellationToken ct)
        => TypedResults.Ok(await sender.Send(new GetPermissionScopeQuery(roleGuid,sqlDatabaseGuid),ct));
    public async Task<Ok<PermissionScopeDto>> ChangeScope(ISender sender,ChangePermissionScopeCommand command,CancellationToken ct)
        => TypedResults.Ok(await sender.Send(command,ct));
}
