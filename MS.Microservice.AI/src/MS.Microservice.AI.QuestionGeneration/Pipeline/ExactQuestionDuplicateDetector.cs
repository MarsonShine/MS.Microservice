using System.Security.Cryptography;
using System.Text;
using MS.Microservice.AI.QuestionGeneration.Contracts;

namespace MS.Microservice.AI.QuestionGeneration.Pipeline;

/// <summary>在已有题目和本批已采纳的题目中，按指纹或规范化后的文本查找重复项。</summary>
public sealed class ExactQuestionDuplicateDetector : IQuestionDuplicateDetector
{
    /// <summary>先查上下文，再查批内记录。返回首个匹配项，未匹配时返回空值。</summary>
    public QuestionDuplicateMatch? FindDuplicate(
        QuestionCandidate candidate,
        IQuestionDefinition definition,
        QuestionContextSnapshot context,
        IReadOnlyCollection<QuestionReference> acceptedInBatch)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(acceptedInBatch);

        var comparable = Normalize(definition.BuildComparableText(candidate));
        var fingerprint = Fingerprint(comparable);
        var existing = context.ExistingQuestions
            .Concat(acceptedInBatch)
            .FirstOrDefault(reference =>
                string.Equals(reference.Fingerprint, fingerprint, StringComparison.Ordinal) ||
                string.Equals(Normalize(reference.ComparableText), comparable, StringComparison.Ordinal));
        return existing is null
            ? null
            : new(existing.Fingerprint, "An exact normalized question already exists.");
    }

    /// <summary>按题型定义提取比较文本，去除首尾空白、转为小写并合并连续空格后生成题目指纹。</summary>
    public static QuestionReference CreateReference(
        QuestionCandidate candidate,
        IQuestionDefinition definition)
    {
        var comparable = Normalize(definition.BuildComparableText(candidate));
        return new(Fingerprint(comparable), comparable);
    }

    private static string Normalize(string value) =>
        string.Join(' ', value.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string Fingerprint(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
