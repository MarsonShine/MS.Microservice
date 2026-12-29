using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MS.Microservice.Lab.Application.Commands;

// 两个命令的构造函数接收 Base64，属性返回解码后的密码。先校验 JSON，避免 MVC 读取属性时才抛出格式异常。
internal sealed class UserCommandPasswordConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || reader.GetString() is not { } encoded || !Base64.IsValid(encoded))
        {
            throw new JsonException("密码必须使用 Base64 编码。");
        }

        return encoded;
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        => writer.WriteBase64StringValue(Encoding.UTF8.GetBytes(value));
}
