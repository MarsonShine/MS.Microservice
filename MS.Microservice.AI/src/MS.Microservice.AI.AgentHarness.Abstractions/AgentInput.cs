using System.Security.Cryptography;
using System.Text;

namespace MS.Microservice.AI.AgentHarness.Abstractions;

/// <summary>只保存原始资料的定位信息。宿主按运行范围和指定版本读取，不能用当前最新版代替。</summary>
public sealed record AgentInputReference(string Id, string Version, string ContentId)
{
    /// <summary>按原文的 UTF-8 字节计算标识。即使版本号没变，内容被替换时也能拒绝继续执行。</summary>
    public static AgentInputReference Create(string id, string version, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(content);
        return new(id, version, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))));
    }
}

/// <summary>一次推进期间供可信领域代码使用的原文。原文不写入运行快照，也不交给模型网关。</summary>
public sealed record AgentInput(AgentInputReference Reference, string Content);

/// <summary>从业务存储读取当前运行有权使用的原始版本。找不到或没有权限时返回空值。</summary>
public delegate ValueTask<string?> InputLoader(RunKey scope, AgentInputReference input, CancellationToken token);
