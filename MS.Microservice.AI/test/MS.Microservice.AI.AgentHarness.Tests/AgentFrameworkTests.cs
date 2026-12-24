using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Xunit;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class AgentFrameworkTests
{
    [Fact]
    public async Task Workflow_passes_user_data_to_the_configured_client_once()
    {
        using var client = new RecordingClient();
        var agent = new ChatClientAgent(client, instructions: "仅查询保修状态");
        Func<string, CancellationToken, ValueTask<string>> query = async (input, token) =>
            (await agent.RunAsync(input, cancellationToken: token)).Text;
        var step = query.BindAsExecutor("query");
        var workflow = new WorkflowBuilder(step).WithOutputFrom(step).Build();

        await using var run = await InProcessExecution.RunAsync(workflow, "设备 A");

        var output = Assert.Single(run.OutgoingEvents.OfType<WorkflowOutputEvent>());
        Assert.Equal("保修期内", output.Data);
        var request = Assert.Single(client.Requests);
        Assert.Equal("设备 A", Assert.Single(request, m => m.Role == ChatRole.User).Text);
        Assert.DoesNotContain(request, m => m.Role == ChatRole.System && m.Text.Contains("设备 A"));
    }

    [Fact]
    public async Task Cancellation_during_chat_does_not_retry()
    {
        using var source = new CancellationTokenSource();
        using var client = new RecordingClient(source.Cancel);
        var agent = new ChatClientAgent(client);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => agent.RunAsync("设备 A", cancellationToken: source.Token));

        Assert.Single(client.Requests);
    }

    private sealed class RecordingClient(Action? onRequest = null) : IChatClient
    {
        public List<ChatMessage[]> Requests { get; } = [];

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(messages.ToArray());
            onRequest?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "保修期内")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
