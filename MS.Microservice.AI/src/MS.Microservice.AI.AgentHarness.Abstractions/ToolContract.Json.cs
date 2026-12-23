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

    /// <summary>为参数声明专用 DTO。只把允许提交的字段放进 DTO，通过结构检查后再判断业务约束。</summary>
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

    /// <summary>结构化参数按 DTO 声明顺序重新序列化，避免相同请求因字段顺序不同而产生不同的写入内容。</summary>
    public string NormalizeArgument(string argument) => Normalize is null ? argument : Normalize(argument);
}
