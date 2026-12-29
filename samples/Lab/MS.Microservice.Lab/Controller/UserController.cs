using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Models;
using MS.Microservice.Lab.Application.Queries.Constract;
using MS.Microservice.Lab.Application.Users;
using MS.Microservice.Lab.Infrastructure.Http;
using System.Net;
using Wolverine;

namespace MS.Microservice.Lab.Controller
{
    [ApiController]
    [Route("api/v1/[controller]")]
    [Authorize]
    public class UserController(
        IMessageBus messageBus,
        IUserQuery userQuery,
        IUserCreateAppService userCreateAppService,
        IUserModifyAppService userModifyAppService) : ControllerBase
    {
        private readonly IMessageBus _messageBus = messageBus;
        private readonly IUserQuery _userQuery = userQuery;
        private readonly IUserCreateAppService _userCreateAppService = userCreateAppService;
        private readonly IUserModifyAppService _userModifyAppService = userModifyAppService;

        /// <summary>
        /// 创建用户
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>        
        [HttpPost("create")]
        [Authorize(Policy = LabPermissions.CreateUsers)]
        [ProducesResponseType(typeof(ResultDto<bool>), (int)HttpStatusCode.OK)]
        [ProducesResponseType(typeof(ProblemDetails), (int)HttpStatusCode.BadRequest)]
        [ProducesResponseType(typeof(ProblemDetails), (int)HttpStatusCode.Conflict)]
        public async Task<IActionResult> CreateUser([FromBody] UserCreatedCommand request)
        {
            var result = await _userCreateAppService.CreateAsync(request, HttpContext.RequestAborted);
            return result.Match<IActionResult>(WriteError, WriteSuccess);
        }


        /// <summary>
        /// 用户列表
        /// </summary>
        /// <param name="account">账号（精准查找）</param>
        /// <param name="pagedRequest"></param>
        /// <returns></returns>
        [HttpGet("list")]
        [Authorize(Policy = LabPermissions.ReadUsers)]
        [ProducesResponseType(typeof(ResultDto<PagedResultDto<UserPagedResponse>>), (int)HttpStatusCode.OK)]
        [ProducesResponseType((int)HttpStatusCode.BadRequest)]
        public async Task<IActionResult> List([FromQuery] string account, [FromQuery] PagedRequestDto pagedRequest)
        {
            var list = await _userQuery.GetPagedAsync(account, pagedRequest.PageIndex, pagedRequest.PageSize, HttpContext.RequestAborted);
            return Ok(new ResultDto<PagedResultDto<UserPagedResponse>>(list));
        }

        /// <summary>
        /// 角色列表
        /// </summary>
        /// <returns></returns>
        [HttpGet("role/list")]
        [Authorize(Policy = LabPermissions.ReadRoles)]
        [ProducesResponseType(typeof(ResultDto<List<RoleResponse>>), (int)HttpStatusCode.OK)]
        [ProducesResponseType((int)HttpStatusCode.BadRequest)]
        public async Task<IActionResult> RoleList()
        {
            var list = await _userQuery.GetAllRoleAsync(HttpContext.RequestAborted);
            return Ok(new ResultDto<List<RoleResponse>>(list));
        }

        /// <summary>
        /// 修改用户(角色)
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>        
        [HttpPost("modify")]
        [Authorize(Policy = LabPermissions.UpdateUsers)]
        [ProducesResponseType(typeof(ResultDto<bool>), (int)HttpStatusCode.OK)]
        [ProducesResponseType(typeof(ProblemDetails), (int)HttpStatusCode.BadRequest)]
        [ProducesResponseType(typeof(ProblemDetails), (int)HttpStatusCode.NotFound)]
        public async Task<IActionResult> Modify([FromBody] UserModifyCommand request)
        {
            var result = await _messageBus.InvokeAsync<UserModifyResult>(request, HttpContext.RequestAborted);
            return result.Success
                ? WriteSuccess(true)
                : WriteError(result.Failure ?? Error.Unexpected("用户修改失败。"));
        }

        /// <summary>
        /// 修改用户(角色) - 函数式组合示例
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        [HttpPost("modify-functional")]
        [Authorize(Policy = LabPermissions.UpdateUsers)]
        [ProducesResponseType(typeof(ResultDto<bool>), (int)HttpStatusCode.OK)]
        [ProducesResponseType(typeof(ProblemDetails), (int)HttpStatusCode.BadRequest)]
        [ProducesResponseType(typeof(ProblemDetails), (int)HttpStatusCode.NotFound)]
        public async Task<IActionResult> ModifyFunctional([FromBody] UserModifyCommand request)
        {
            var result = await _userModifyAppService.ModifyAsync(request, HttpContext.RequestAborted);
            return result.Match<IActionResult>(WriteError, WriteSuccess);
        }

        private IActionResult WriteSuccess(bool success)
            => Ok(new ResultDto<bool>(success, true, "", 200));

        private IActionResult WriteError(Error error)
            => error == UserWriteAccess.Forbidden ? Forbid() : this.ToProblem(error);
    }
}
