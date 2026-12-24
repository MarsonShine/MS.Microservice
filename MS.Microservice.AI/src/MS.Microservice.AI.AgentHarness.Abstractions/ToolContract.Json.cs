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

    /// <summary>用同一个 DTO 生成工具的 JSON 参数说明并解析实际参数。</summary>
    /// <remarks>DTO 只应包含允许调用方填写的字段。必填字段请用 required 属性或没有默认值的构造参数声明。
    /// 重复字段和未声明的字段会被拒绝。解析成功后，再由 <paramref name="acceptsInput"/> 检查业务条件。</remarks>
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

    /// <summary>将 JSON 参数按工具的 DTO 重新序列化，统一字段顺序。</summary>
    /// <remarks>普通字符串原样返回。JSON 无法解析为指定类型时抛出 <see cref="JsonException"/>。
    /// 字段顺序一致并不能证明是同一笔业务，去重时仍要核对 <see cref="WritePlan.Intent"/>。</remarks>
    public string NormalizeArgument(string argument) => Normalize is null ? argument : Normalize(argument);
}
