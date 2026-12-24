using System.Text.Json;

namespace MS.Microservice.AI.QuestionGeneration.Serialization;

/// <summary>约定出题请求的序列化、模型输出的结构和本地解析规则。</summary>
public interface IQuestionJsonContract
{
    /// <summary>为指定响应类型生成请求结构化输出所需的 JSON Schema。</summary>
    JsonElement GetStrictSchema(Type responseType);

    /// <summary>将出题资料序列化为用户消息中的 JSON。</summary>
    string Serialize(object value);

    /// <summary>按指定类型解析模型正文。无法解析为约定结构时应抛出 <see cref="JsonException"/>，由调用方记录格式失败。</summary>
    object Deserialize(string response, Type responseType);
}
