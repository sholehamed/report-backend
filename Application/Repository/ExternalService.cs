using Application.Common.Exceptions;
using Application.Common.Utility.Security;

namespace Application.Repository;

public class ExternalService
{
    //private OrgLocationGRPC OrgLocationGrpc;
    //private UserRoleGRPC UserRoleGrpc;
    private AuthService AuthService;

    public ExternalService(
        AuthService authService)
    {
        //OrgLocationGrpc = orgLocationGrpc;
        //UserRoleGrpc = userRoleGrpc;
        AuthService = authService;
    }

    public async Task<Guid> GetCurrentOrgLocation()
    {
        //long UserRoleGkey = AuthService.GetUserRoleGkey();
        //GetUserRoleInfoReply Reply = await UserRoleGrpc.GetUserRoleInfo(UserRoleGkey);
        return Guid.Parse("Reply.OrgLocationGUID");
    }

    public async Task ValidateOrglocation(Guid orgLocationGUID)
    {
        Guid CurrentOrgLocation = await GetCurrentOrgLocation();
        if (CurrentOrgLocation != orgLocationGUID)
        {
            throw new ServiceExeption("خطای امنیتی رخ داده است");
        }
    }
}