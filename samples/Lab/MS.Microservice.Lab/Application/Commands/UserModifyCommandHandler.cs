using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Application.Users;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using Wolverine.Attributes;

namespace MS.Microservice.Lab.Application.Commands;

// Wolverine 会拆分元组。保留单个响应，并把原始错误传给 HTTP 层。
public sealed record UserModifyResult(bool Success, string? Message)
{
    internal Error? Failure
    {
        get; init;
    }
}

public class UserModifyCommandHandler
{
    private readonly IUserModifyAppService _service;

    internal UserModifyCommandHandler(IUserModifyAppService service)
    {
        _service = service;
    }

    public UserModifyCommandHandler(
        IUserDomainService userDomainService,
        CurrentUserResolver currentUserResolver,
        IUserPasswordService userPasswordService)
        : this(new UserModifyAppService(userDomainService, currentUserResolver, userPasswordService))
    {
    }

    public static async Task<UserModifyResult> HandleAsync(
        UserModifyCommand request, UserModifyCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler._service.ModifyAsync(request, cancellationToken);
        return result.Match(
            left: error => new UserModifyResult(false, error == UserWriteAccess.Forbidden ? error.Code : error.Message)
            {
                Failure = error
            },
            right: success => new UserModifyResult(success, null));
    }

    [WolverineIgnore]
    public async Task<(bool, string?)> Handle(UserModifyCommand request, CancellationToken cancellationToken)
    {
        var result = await HandleAsync(request, this, cancellationToken);
        return (result.Success, result.Message);
    }
}
