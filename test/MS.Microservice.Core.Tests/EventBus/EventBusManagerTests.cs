// BEGIN: 8d7f5e3b1f4c
using System.Threading.Tasks;
using MS.Microservice.Core.EventBus;

#pragma warning disable CS0618 // Exercise the legacy contract throughout its deprecation window.
namespace MS.Microservice.Core.Tests.EventBus
{
    public class EventBusManagerTests
    {
        [Fact]
        public async Task PublishAsync_Should_Invoke_All_Event_Handlers()
        {
            // Arrange
            var eventBus = new EventBusManager();
            var eventHandler1 = new TestEventHandler();
            var eventHandler2 = new TestEventHandler();
            eventBus.Subscribe<TestEvent, TestEventHandler>(eventHandler1);
            eventBus.Subscribe<TestEvent, TestEventHandler>(eventHandler2);
            var testEvent = new TestEvent();

            // Act
            await eventBus.PublishAsync(testEvent);

            // Assert
            Assert.True(eventHandler1.HandledEvent);
            Assert.True(eventHandler2.HandledEvent);
        }

        [Fact]
        public void Subscribe_Should_Add_Event_Handler_To_Event_Handlers_List()
        {
            // Arrange
            var eventBus = new EventBusManager();
            var eventHandler = new TestEventHandler();

            // Act
            eventBus.Subscribe<TestEvent, TestEventHandler>(eventHandler);

            // Assert
            Assert.Contains(eventHandler, eventBus.GetEventHandlers<TestEvent>());
        }

        [Fact]
        public void UnSubscribe_Should_Remove_Event_Handler_From_Event_Handlers_List()
        {
            // Arrange
            var eventBus = new EventBusManager();
            var eventHandler = new TestEventHandler();
            eventBus.Subscribe<TestEvent, TestEventHandler>(eventHandler);

            // Act
            eventBus.UnSubscribe<TestEvent, TestEventHandler>(eventHandler);

            // Assert
            Assert.DoesNotContain(eventHandler, eventBus.GetEventHandlers<TestEvent>());
        }

        [Fact]
        public async Task InFlightPublicationAndExistingSnapshotKeepSubscriptionsInOrder()
        {
            var bus = new EventBusManager();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = new List<string>();
            var first = new CallbackHandler(async () =>
            {
                calls.Add("first");
                entered.TrySetResult();
                await resume.Task;
            });
            var second = new CallbackHandler(() =>
            {
                calls.Add("second");
                return Task.CompletedTask;
            });
            bus.Subscribe<TestEvent, CallbackHandler>(first);
            bus.Subscribe<TestEvent, CallbackHandler>(second);
            bus.Subscribe<TestEvent, CallbackHandler>(second);
            var snapshot = bus.GetEventHandlers<TestEvent>();
            var publishing = bus.PublishAsync(new TestEvent());
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            bus.UnSubscribe<TestEvent, CallbackHandler>(second);
            bus.UnSubscribe<TestEvent, CallbackHandler>(first);
            bus.Subscribe<TestEvent, CallbackHandler>(first);
            resume.SetResult();
            await publishing.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(new object[] { first, second, second }, snapshot);
            Assert.Equal(new[] { "first", "second", "second" }, calls);
            calls.Clear();
            await bus.PublishAsync(new TestEvent());
            Assert.Equal(new[] { "second", "first" }, calls);
        }

        private sealed class CallbackHandler(Func<Task> callback) : IEventHandler<TestEvent>
        {
            public Task Handle(TestEvent evt) => callback();
        }

        private class TestEvent : IEvent
        {
        }

        private sealed class DerivedEvent : TestEvent
        {
        }

        [Fact]
        public async Task LegacyPublicationUsesTheDeclaredEventType()
        {
            var bus = new EventBusManager();
            var handler = new TestEventHandler();
            bus.Subscribe<TestEvent, TestEventHandler>(handler);
            var message = new DerivedEvent();
            await bus.PublishAsync(message);
            Assert.False(handler.HandledEvent);
            await bus.PublishAsync<TestEvent>(message);
            Assert.True(handler.HandledEvent);
        }

        private class TestEventHandler : IEventHandler<TestEvent>
        {
            public bool HandledEvent
            {
                get; private set;
            }

            public Task Handle(TestEvent evt)
            {
                HandledEvent = true;
                return Task.CompletedTask;
            }
        }
    }
}
// END: 8d7f5e3b1f4c
#pragma warning restore CS0618
