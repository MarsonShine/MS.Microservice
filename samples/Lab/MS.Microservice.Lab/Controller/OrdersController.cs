using Microsoft.AspNetCore.Authorization;
using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Lab.Infrastructure.Http;
using Microsoft.AspNetCore.Mvc;
using MS.Microservice.Core.Dto;
using MS.Microservice.Lab.Application.Models.Orders;
using MS.Microservice.Lab.Application.Orders;
using MS.Microservice.Lab.Infrastructure.Labs;
using System.Net;

namespace MS.Microservice.Lab.Controller
{
    /// <summary>
    /// 订单事件溯源示例控制器。
    /// 用于演示从 Controller -> Application -> Domain(Core) -> Infrastructure(PostgreSQL) 的完整调用链。
    /// </summary>
    [LabOnly]
    [Authorize]
    [ApiController]
    [Route("api/v1/[controller]")]
    public sealed class OrdersController : ControllerBase
    {
        private readonly IOrderWorkflowAppService _workflowAppService;
        private readonly IOrderQueryAppService _queryAppService;

        public OrdersController(IOrderWorkflowAppService workflowAppService, IOrderQueryAppService queryAppService)
        {
            _workflowAppService = workflowAppService;
            _queryAppService = queryAppService;
        }

        /// <summary>
        /// 创建订单并追加 <c>OrderCreated</c> 事件。
        /// </summary>
        [Authorize(Policy = LabPermissions.CreateOrders)]
        [HttpPost("{orderId:guid}/create")]
        [ProducesResponseType(typeof(ResultDto<OrderCommandResult>), (int)HttpStatusCode.OK)]
        [ProducesResponseType((int)HttpStatusCode.NotFound)]
        public Task<IActionResult> Create(Guid orderId, [FromBody] CreateOrderRequest request)
            => ExecuteAsync(orderId, _workflowAppService.CreateAsync(orderId, request, HttpContext.RequestAborted));

        /// <summary>
        /// 向订单追加 <c>OrderItemAdded</c> 事件。
        /// </summary>
        [HttpPost("{orderId:guid}/items/add")]
        [ProducesResponseType(typeof(ResultDto<OrderCommandResult>), (int)HttpStatusCode.OK)]
        [ProducesResponseType((int)HttpStatusCode.NotFound)]
        public Task<IActionResult> AddItem(Guid orderId, [FromBody] AddOrderItemRequest request)
            => ExecuteAsync(orderId, _workflowAppService.AddItemAsync(orderId, request, HttpContext.RequestAborted));

        /// <summary>
        /// 向订单追加 <c>OrderItemRemoved</c> 事件。
        /// </summary>
        [HttpPost("{orderId:guid}/items/remove")]
        [ProducesResponseType(typeof(ResultDto<OrderCommandResult>), (int)HttpStatusCode.OK)]
        [ProducesResponseType((int)HttpStatusCode.NotFound)]
        public Task<IActionResult> RemoveItem(Guid orderId, [FromBody] RemoveOrderItemRequest request)
            => ExecuteAsync(orderId, _workflowAppService.RemoveItemAsync(orderId, request, HttpContext.RequestAborted));

        /// <summary>
        /// 确认订单并追加 <c>OrderConfirmed</c> 事件。
        /// </summary>
        [HttpPost("{orderId:guid}/confirm")]
        [ProducesResponseType(typeof(ResultDto<OrderCommandResult>), (int)HttpStatusCode.OK)]
        [ProducesResponseType((int)HttpStatusCode.NotFound)]
        public Task<IActionResult> Confirm(Guid orderId)
            => ExecuteAsync(orderId, _workflowAppService.ConfirmAsync(orderId, HttpContext.RequestAborted));

        /// <summary>
        /// 取消订单并追加 <c>OrderCancelled</c> 事件。
        /// </summary>
        [HttpPost("{orderId:guid}/cancel")]
        [ProducesResponseType(typeof(ResultDto<OrderCommandResult>), (int)HttpStatusCode.OK)]
        [ProducesResponseType((int)HttpStatusCode.NotFound)]
        public Task<IActionResult> Cancel(Guid orderId, [FromBody] CancelOrderRequest request)
            => ExecuteAsync(orderId, _workflowAppService.CancelAsync(orderId, request, HttpContext.RequestAborted));

        /// <summary>
        /// 查询订单详情：同时返回事件流重放结果与投影后的读模型信息。
        /// </summary>
        [HttpGet("{orderId:guid}")]
        [ProducesResponseType(typeof(ResultDto<OrderDetailsResponse>), (int)HttpStatusCode.OK)]
        [ProducesResponseType((int)HttpStatusCode.NotFound)]
        public async Task<IActionResult> Get(Guid orderId)
        {
            var order = await _queryAppService.GetAsync(orderId, HttpContext.RequestAborted);
            if (order is null)
            {
                return Missing(orderId);
            }

            return Ok(new ResultDto<OrderDetailsResponse>(order));
        }

        private NotFoundObjectResult Missing(Guid orderId)
            => NotFound(new ResultDto(string.Format(LabResource.Text(HttpContext, "OrderMissing"), orderId), 404));

        private async Task<IActionResult> ExecuteAsync(Guid orderId, Task<Either<Error, OrderCommandResult>> action)
        {
            var result = await action;
            if (result.IsLeft && result.Left.Code == "not_found")
            {
                return Missing(orderId);
            }

            return Ok(result.Match(
                left: error => new ResultDto<OrderCommandResult>(default!, false, error.ToDisplayMessage(), 200),
                right: success => new ResultDto<OrderCommandResult>(success, true, string.Empty, 200)));
        }
    }
}
