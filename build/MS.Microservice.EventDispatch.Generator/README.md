# 显式事件族分派

在定义事件的项目引用 `MS.Microservice.EventDispatch.Generator`，用 `[EventFamily]` 列出需要共同处理的事件。编译器会在同一程序集中生成公开接口和分派方法。引用这个程序集的投影可以直接实现接口。

```csharp
using MS.Microservice.EventDispatch;

[EventFamily(typeof(Opened), typeof(Closed))]
public abstract record TicketEvent;
public sealed record Opened(string Title) : TicketEvent;
public sealed record Closed : TicketEvent;

public sealed class TicketStatus : ITicketEventHandler<string>
{
    public string Apply(string state, Opened value) => value.Title;
    public string Apply(string state, Closed value) => "closed";
}
```

调用 `TicketEventDispatch.Apply(previousStatus, nextEvent, handler)` 即可得到新状态。读模型也可以在处理方法里修改并返回同一个对象。新增已声明事件后，每个遗漏相应重载的处理器都会收到 C# 编译错误，错误消息包含处理器名和事件类型。

事件族是公开的顶层非泛型抽象类或记录。每个成员都是公开、密封的顶层非泛型派生类或记录。空列表、重复成员和不符合条件的类型会触发 `MSED001`。运行时收到未列入声明的派生类型时，分派会抛出 `NotSupportedException`，调用方应在分派成功后才推进检查点。

事件名称、序列化、存储版本和事务由应用管理。Lab 订单示例在领域层声明五种事件，基础设施层的投影通过项目引用使用同一个接口。
