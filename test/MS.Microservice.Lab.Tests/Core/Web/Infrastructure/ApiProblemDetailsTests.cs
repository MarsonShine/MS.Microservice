using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using MS.Microservice.Localization.AspNetCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MS.Microservice.Core.Functional;
using MS.Microservice.Core.Identity;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Exception;
using MS.Microservice.Domain.Identity.Token;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Application.Models.AccountRequests;
using MS.Microservice.Lab.Application.Tools;
using MS.Microservice.Lab.Application.Users;
using MS.Microservice.Lab.Controller;
using MS.Microservice.Lab.Infrastructure.Filters;
using MS.Microservice.Lab.Infrastructure.Http;
using NSubstitute;
using System.Security.Claims;
using System.Text;
using System.Text.Json;

namespace MS.Microservice.Core.Tests.Web.Infrastructure;

public class ApiProblemDetailsTests
{
    [Theory]
    [InlineData(true, "en-US", "Bad Request", "Account and password are required.", "An unexpected error occurred.")]
    [InlineData(true, "zh-CN", "请求无效", "账号和密码不能为空。", ApiProblemDetails.UnexpectedDetail)]
    [InlineData(false, "en-US", "Bad Request", "账号和密码不能为空。", ApiProblemDetails.UnexpectedDetail)]
    [InlineData(false, "zh-CN", "Bad Request", "账号和密码不能为空。", ApiProblemDetails.UnexpectedDetail)]
    public async Task RequestLanguageControlsLabErrors(bool enabled, string language, string title, string detail, string unexpected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPlatformLocalization(options => options.Enabled = enabled);
        await using var app = builder.Build();
        if (!enabled)
        {
            app.UseRequestLocalization(language);
        }
        app.UsePlatformLocalization();
        app.Run(async context =>
        {
            var controller = new AccountController(null!, null!, null!, null!)
            {
                ControllerContext = new ControllerContext { HttpContext = context }
            };
            var result = await controller.Login(new LoginRequest { Account = "", Password = "" });
            var problem = Assert.IsType<ProblemDetails>(Assert.IsType<ObjectResult>(result).Value);
            Assert.Equal(title, problem.Title);
            Assert.Equal(detail, problem.Detail);
            Assert.Equal("validation", problem.Extensions["code"]);
            Assert.Equal(400, problem.Status);
            var failure = ApiProblemDetails.FromException(context, new Exception("private"));
            Assert.Equal(unexpected, failure.Detail);
            Assert.Equal(500, failure.Status);

            var action = new ControllerActionDescriptor { AttributeRouteInfo = new AttributeRouteInfo { Template = "tools" } };
            var filter = new ExceptionContext(new ActionContext(context, new RouteData(), action), [])
            {
                Exception = new TimeoutException("private")
            };
            new ToolDemoExceptionFilter(NullLogger<ToolDemoExceptionFilter>.Instance).OnException(filter);
            var timeout = Assert.IsType<ProblemDetails>(Assert.IsType<ObjectResult>(filter.Result).Value);
            Assert.Equal(504, timeout.Status);
            Assert.Equal(enabled && language == "en-US"
                ? "Processing timed out. Retry with a smaller input or shorter segment."
                : "工具处理超时，请缩小输入或选段后重试。", timeout.Detail);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        using var response = await client.GetAsync("/");
        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public void ToolFailureLogsRouteTemplateWithoutRequestOrExceptionText()
    {
        var logger = Substitute.For<ILogger<ToolDemoExceptionFilter>>();
        var http = CreateHttpContext();
        http.Request.Path = "/tools/untrusted";
        var action = new ControllerActionDescriptor
        {
            AttributeRouteInfo = new AttributeRouteInfo { Template = "tools/{id}" }
        };
        var context = new ExceptionContext(new ActionContext(http, new RouteData(), action), [])
        {
            Exception = new ArgumentException("untrusted\r\nmessage")
        };

        new ToolDemoExceptionFilter(logger).OnException(context);

        var log = Assert.Single(logger.ReceivedCalls()).GetArguments();
        Assert.Contains("tools/{id}", log[2]!.ToString());
        Assert.DoesNotContain("untrusted", log[2]!.ToString());
        Assert.Null(log[3]);
        Assert.True(context.ExceptionHandled);
    }

    [Theory]
    [InlineData(true, true, 401)]
    [InlineData(false, false, 401)]
    [InlineData(false, true, 200)]
    public async Task LoginOnlyIssuesTokenForEnabledVerifiedUser(bool disabled, bool verified, int status)
    {
        var user = new LoginUser(disabled);
        var users = Substitute.For<IUserDomainService>();
        var passwords = Substitute.For<IUserPasswordService>();
        var tokens = Substitute.For<ITokenGenerator>();
        using var cancellation = new CancellationTokenSource();
        var http = CreateHttpContext();
        http.RequestAborted = cancellation.Token;
        users.FindAsync("demo", cancellation.Token).Returns(user);
        passwords.VerifyAndUpgradeAsync(user, "password", cancellation.Token).Returns(verified);
        tokens.Generate(user).Returns("token");
        var controller = new AccountController(null!, tokens, users, passwords)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        var result = await controller.Login(new LoginRequest
        {
            Account = "demo",
            Password = Convert.ToBase64String("password"u8)
        });

        Assert.Equal(status, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        await passwords.Received(disabled ? 0 : 1).VerifyAndUpgradeAsync(user, "password", cancellation.Token);
        await tokens.Received(status == 200 ? 1 : 0).Generate(user);
    }

    private sealed class LoginUser : User
    {
        public LoginUser(bool disabled)
            : base("demo", "unused", ModernPasswordSaltMarker, disabled, "13800138000", 1, 1,
                "demo@example.test", "Demo", "demo", "demo-id")
        {
            Id = 1;
        }
    }

    [Theory]
    [InlineData("validation", StatusCodes.Status400BadRequest)]
    [InlineData("unauthorized", StatusCodes.Status401Unauthorized)]
    [InlineData("not_found", StatusCodes.Status404NotFound)]
    [InlineData("conflict", StatusCodes.Status409Conflict)]
    [InlineData("unexpected", StatusCodes.Status500InternalServerError)]
    public void FromError_MapsStableCodeToHttpStatus(string code, int expectedStatus)
    {
        var context = CreateHttpContext();
        var error = new Error(code, "safe message", ["safe detail"]);

        var problem = ApiProblemDetails.FromError(context, error);

        Assert.Equal(expectedStatus, problem.Status);
        Assert.Equal(code, problem.Extensions["code"]);
        Assert.Equal("trace-123", problem.Extensions["traceId"]);
        if (expectedStatus >= 500)
        {
            Assert.Equal(ApiProblemDetails.UnexpectedDetail, problem.Detail);
            Assert.DoesNotContain("errors", problem.Extensions.Keys);
        }
        else
        {
            Assert.Equal("safe message", problem.Detail);
            Assert.True(problem.Extensions.ContainsKey("errors"));
        }
    }

    [Fact]
    public async Task GlobalExceptionHandler_WhenExceptionIsUnexpected_HidesRawMessage()
    {
        var context = CreateHttpContext();
        context.Response.Body = new MemoryStream();
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);

        var handled = await handler.TryHandleAsync(
            context,
            new InvalidOperationException("database-secret-details"),
            CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Equal(ApiProblemDetails.ContentType, context.Response.ContentType);
        using var document = await ReadResponseAsync(context);
        Assert.Equal(ApiProblemDetails.UnexpectedDetail, document.RootElement.GetProperty("detail").GetString());
        Assert.Equal("unexpected", document.RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("database-secret-details", document.RootElement.GetRawText());
    }

    [Fact]
    public async Task GlobalExceptionHandler_WhenDomainExceptionHasHttpCode_UsesThatCode()
    {
        var context = CreateHttpContext();
        context.Response.Body = new MemoryStream();
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);

        await handler.TryHandleAsync(
            context,
            new DomainException(StatusCodes.Status409Conflict, "用户已存在"),
            CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        using var document = await ReadResponseAsync(context);
        Assert.Equal("用户已存在", document.RootElement.GetProperty("detail").GetString());
        Assert.Equal("domain_error", document.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task AccountLogin_WhenPasswordEncodingIsInvalid_ReturnsBadRequestProblem()
    {
        var controller = CreateAccountController();

        var result = await controller.Login(new LoginRequest
        {
            Account = "demo",
            Password = "not-base64"
        });

        AssertProblem(result, StatusCodes.Status400BadRequest, "validation");
    }

    [Fact]
    public async Task AccountLogin_WhenCredentialsAreInvalid_ReturnsUnauthorizedProblem()
    {
        var userDomainService = Substitute.For<IUserDomainService>();
        userDomainService
            .FindAsync("demo", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<MS.Microservice.Domain.Aggregates.IdentityModel.User?>(null));
        var controller = CreateAccountController(userDomainService);

        var result = await controller.Login(new LoginRequest
        {
            Account = "demo",
            Password = Convert.ToBase64String(Encoding.UTF8.GetBytes("Password123"))
        });

        AssertProblem(result, StatusCodes.Status401Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task AccountAuth_UsesPhoneClaimToLoadCurrentUser()
    {
        const string account = "13800138000";
        var user = new User(account, "unused", User.ModernPasswordSaltMarker, false,
            account, 0, 0, "test@example.com", "Test User", account, "test-id");
        var userDomainService = Substitute.For<IUserDomainService>();
        userDomainService.FindAsync(account, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<User?>(user));
        var controller = CreateAccountController(userDomainService);
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(JwtClaimTypes.PhoneNumber, account)], "Bearer"));

        var result = await controller.Auth();

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.IsType<MS.Microservice.Domain.Identity.ActionResult>(ok.Value);
        await userDomainService.Received(1).FindAsync(account, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AccountAuth_WhenPhoneClaimIsMissing_ReturnsUnauthorizedProblem()
    {
        var controller = CreateAccountController();

        AssertProblem(await controller.Auth(), StatusCodes.Status401Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task AccountAuth_WhenAccountNoLongerExists_ReturnsUnauthorizedProblem()
    {
        const string account = "13800138000";
        var userDomainService = Substitute.For<IUserDomainService>();
        userDomainService.FindAsync(account, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<User?>(null));
        var controller = CreateAccountController(userDomainService);
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(JwtClaimTypes.PhoneNumber, account)], "Bearer"));

        AssertProblem(await controller.Auth(), StatusCodes.Status401Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task UserCreate_WhenApplicationReturnsConflict_ReturnsConflictProblem()
    {
        var createService = Substitute.For<IUserCreateAppService>();
        createService
            .CreateAsync(Arg.Any<UserCreatedCommand>(), Arg.Any<CancellationToken>())
            .Returns((Either<Error, bool>)F.Left(Error.Conflict("用户已存在")));
        var controller = new UserController(null!, null!, createService, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = CreateHttpContext() }
        };

        var result = await controller.CreateUser(new UserCreatedCommand(
            "demo",
            "Demo",
            Convert.ToBase64String(Encoding.UTF8.GetBytes("Password123")),
            "13800138000",
            "demo@example.com",
            []));

        AssertProblem(result, StatusCodes.Status409Conflict, "conflict");
    }

    [Fact]
    public async Task UserModifyFunctional_WhenUserIsMissing_ReturnsNotFoundProblem()
    {
        var modifyService = Substitute.For<IUserModifyAppService>();
        modifyService
            .ModifyAsync(Arg.Any<UserModifyCommand>(), Arg.Any<CancellationToken>())
            .Returns((Either<Error, bool>)F.Left(Error.NotFound("用户不存在")));
        var controller = new UserController(null!, null!, null!, modifyService)
        {
            ControllerContext = new ControllerContext { HttpContext = CreateHttpContext() }
        };

        var result = await controller.ModifyFunctional(new UserModifyCommand(
            "demo",
            "Demo",
            string.Empty,
            "13800138000",
            "demo@example.com",
            []));

        AssertProblem(result, StatusCodes.Status404NotFound, "not_found");
    }

    private static AccountController CreateAccountController(IUserDomainService? userDomainService = null)
    {
        var controller = new AccountController(
            null!,
            null!,
            userDomainService ?? Substitute.For<IUserDomainService>(),
            Substitute.For<IUserPasswordService>())
        {
            ControllerContext = new ControllerContext { HttpContext = CreateHttpContext() }
        };
        return controller;
    }

    private static DefaultHttpContext CreateHttpContext()
        => new()
        {
            TraceIdentifier = "trace-123"
        };

    private static void AssertProblem(IActionResult result, int expectedStatus, string expectedCode)
    {
        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(expectedStatus, objectResult.StatusCode);
        Assert.Contains(ApiProblemDetails.ContentType, objectResult.ContentTypes);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal(expectedStatus, problem.Status);
        Assert.Equal(expectedCode, problem.Extensions["code"]);
    }

    private static async Task<JsonDocument> ReadResponseAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return await JsonDocument.ParseAsync(context.Response.Body);
    }
}
