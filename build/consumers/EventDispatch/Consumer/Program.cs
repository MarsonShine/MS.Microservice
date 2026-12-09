using @event.变更;

var projection = new Projection();
Event[] history = [new First(), new Second(), new Third(), new Fourth(), new Fifth()];
var state = 0;
foreach (var value in history)
{
    state = EventDispatch.Apply(state, value, projection);
}

return state == 12345 ? 0 : 1;

sealed class Projection : IEventHandler<int>
{
    public int Apply(int state, First value) => state * 10 + 1;
    public int Apply(int state, Second value) => state * 10 + 2;
    public int Apply(int state, Third value) => state * 10 + 3;
    public int Apply(int state, Fourth value) => state * 10 + 4;
    public int Apply(int state, Fifth value) => state * 10 + 5;
}
