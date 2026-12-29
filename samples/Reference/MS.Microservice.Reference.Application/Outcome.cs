using MS.Microservice.Core.Functional;
using static MS.Microservice.Core.Functional.F;

namespace MS.Microservice.Reference.Application;

// union 按运行时类型匹配，成功结果不能使用 ReferenceError。
internal union Outcome<T>(ReferenceError, T) where T : class;

internal static class OutcomeExtensions
{
    internal static Either<ReferenceError, T> ToEither<T>(this Outcome<T> result, string emptyMessage) where T : class
        => result switch
        {
            ReferenceError error => Left(error),
            T value => Right(value),
            null => throw new InvalidOperationException(emptyMessage)
        };
}
