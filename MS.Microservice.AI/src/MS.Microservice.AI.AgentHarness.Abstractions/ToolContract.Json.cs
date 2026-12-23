using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace MS.Microservice.AI.AgentHarness.Abstractions;

public sealed partial record ToolContract
{
    private static readonly JsonSerializerOptions Parameters = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    private Func<string, string>? Normalize
    {
        get; init;
    }

    /// <summary>结构化参数的说明由绑定时使用的同一个 DTO 生成。普通字符串工具没有此项。</summary>
    public JsonElement? ArgumentSchema
    {
        get; private init;
    }

    /// <summary>从专用 DTO 生成工具参数说明，先按同一类型绑定参数，再检查领域约束。</summary>
    /// <remarks>只声明允许提交的字段。用必填属性或非可选构造参数约束缺失值，重复和未知字段会被拒绝。</remarks>
    public static ToolContract ForJson<T>(string name, string version, string description,
        Func<T, bool> acceptsInput, Func<string, bool> acceptsOutput) where T : class
    {
        ArgumentNullException.ThrowIfNull(acceptsInput);
        var schema = Parameters.GetJsonSchemaAsNode(typeof(T), new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true
        });
        if (schema["type"]?.ToString() != "object" || schema["properties"] is null)
        {
            throw new ArgumentException("结构化参数必须使用声明了允许字段的对象类型。", nameof(T));
        }

        return new ToolContract(name, version, description, value => acceptsInput(Parse(value)), acceptsOutput)
        {
            ArgumentSchema = JsonSerializer.SerializeToElement(schema),
            Normalize = value => JsonSerializer.Serialize(Parse(value), Parameters)
        };

        static T Parse(string value) => JsonSerializer.Deserialize<T>(value, Parameters)
            ?? throw new JsonException("工具参数不能为空。");
    }

    /// <summary>按 DTO 声明顺序重新序列化参数，字符串工具原样返回。无法绑定的 JSON 会抛出 JsonException。</summary>
    /// <remarks>字段顺序统一后，领域仍需用 WritePlan.Intent 标识同一笔业务。</remarks>
    public string NormalizeArgument(string argument) => Normalize is null ? argument : Normalize(argument);
}
