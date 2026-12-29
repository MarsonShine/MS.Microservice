using Microsoft.AspNetCore.Authorization;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Lab.Application.Identity;

namespace MS.Microservice.Lab.Application.Orders;

internal static class OrderAccess
{
    internal static async Task<bool> CanUseAsync(HttpContext? context, int? ownerId)
    {
        if (context is null || !LabClaims.TryGetUserId(context.User, out var userId))
        {
            return false;
        }

        // 旧事件的 UserId 可能是昵称，不能用来推断账号归属。
        return ownerId == userId || (await context.RequestServices.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(context.User, context, LabPermissions.ManageOrders)).Succeeded;
    }
}
