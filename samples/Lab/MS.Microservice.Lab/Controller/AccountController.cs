using MS.Microservice.Lab.Application.Models.AccountRequests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Text;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Functional;
using MS.Microservice.Core.Identity;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Domain.Identity.Token;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Infrastructure.Http;

namespace MS.Microservice.Lab.Controller;

[Route("api/v1/[controller]")]
[ApiController]
public class AccountController : ControllerBase
{
    private readonly SignInManager _signInManager;
    private readonly ITokenGenerator _tokenGenerator;
    private readonly IUserDomainService _userDomainService;
    private readonly IUserPasswordService _userPasswordService;
    public AccountController(SignInManager signInManager, ITokenGenerator tokenGenerator, IUserDomainService userDomainService, IUserPasswordService userPasswordService)
    {
        _signInManager = signInManager;
        _tokenGenerator = tokenGenerator;
        _userDomainService = userDomainService;
        _userPasswordService = userPasswordService;

    }

    /// <summary>
    /// 登录
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    [HttpPost("login")]
    [ProducesResponseType(typeof(ResultDto<AuthenticateResult>), (int)HttpStatusCode.OK)]
    [ProducesResponseType(typeof(ProblemDetails), (int)HttpStatusCode.BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), (int)HttpStatusCode.Unauthorized)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Account) || string.IsNullOrWhiteSpace(request.Password))
        {
            return this.ToProblem(Error.Validation(LabResource.Text(HttpContext, "Required")));
        }

        string password;
        try
        {
            password = Encoding.UTF8.GetString(Convert.FromBase64String(request.Password));
        }
        catch (FormatException)
        {
            return this.ToProblem(Error.Validation(LabResource.Text(HttpContext, "PasswordFormat")));
        }

        return await AuthenticateAsync(request.Account, password, HttpContext.RequestAborted);
    }

    private async Task<IActionResult> AuthenticateAsync(string account, string password, CancellationToken cancellationToken)
    {
        var user = await _userDomainService.FindAsync(account, cancellationToken);
        if (user is null || user.IsTransient() || user.IsDisabled ||
            !await _userPasswordService.VerifyAndUpgradeAsync(user, password, cancellationToken))
        {
            return this.ToProblem(Error.Unauthorized(LabResource.Text(HttpContext, "InvalidCredentials")));
        }

        var token = await _tokenGenerator.Generate(user);
        return Ok(new ResultDto<AuthenticateResult>(new AuthenticateResult(user, token)));
    }

    /// <summary>
    /// 授权（获取用户有权限的url）
    /// </summary>
    /// <returns></returns>
    [HttpGet("auth")]
    [Authorize(Policy = LabPermissions.ReadPermissions)]
    [ProducesResponseType(typeof(Domain.Identity.ActionResult), (int)HttpStatusCode.OK)]
    public async Task<IActionResult> Auth()
    {
        var account = User.FindFirst(JwtClaimTypes.PhoneNumber)?.Value;
        if (string.IsNullOrWhiteSpace(account))
        {
            return this.ToProblem(Error.Unauthorized(LabResource.Text(HttpContext, "MissingClaim")));
        }

        var user = await _userDomainService.FindAsync(account);
        if (user is null)
        {
            return this.ToProblem(Error.Unauthorized(LabResource.Text(HttpContext, "MissingUser")));
        }

        return Ok(new Domain.Identity.ActionResult(user));
    }
}
