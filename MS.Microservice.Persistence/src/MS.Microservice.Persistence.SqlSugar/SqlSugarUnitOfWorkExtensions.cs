using MS.Microservice.Core.Domain.Repository.SqlSugar;
using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Extension;
using MS.Microservice.Core.Functional;

namespace MS.Microservice.Core.Domain.Repository.Extensions;

public static class SqlSugarUnitOfWorkExtensions
{
    extension(ISqlSugarUnitOfWork unitOfWork)
    {
        public async Task<T> UnitOfWorkAsync<T>(Func<Task<T>> executeAsync)
        {
            await unitOfWork.BeginAsync();
            try
            {
                var result = await executeAsync();
                await unitOfWork.CommitAsync();
                return result;
            }
            catch
            {
                await unitOfWork.RollbackAsync();
                throw;
            }
        }

        public Task UnitOfWorkAsync(Func<Task> executeAsync)
            => unitOfWork.UnitOfWorkAsync(async () =>
            {
                await executeAsync();
                return Unit.Default;
            });

        public Task<Result<T>> UnitOfWorkResultAsync<T>(Func<Task<T>> executeAsync)
            => unitOfWork.UnitOfWorkResultAsync(
                async () => await ResultExtensions.TryAsync(executeAsync));

        public Task<Either<Error, T>> UnitOfWorkEitherAsync<T>(Func<Task<T>> executeAsync)
            => unitOfWork.UnitOfWorkEitherAsync(
                async () => await EitherExtensions.TryAsync(
                    executeAsync,
                    code: "transaction.execute"));

        public async Task<Either<Error, T>> UnitOfWorkEitherAsync<T>(
            Func<Task<Either<Error, T>>> executeAsync)
        {
            try
            {
                return await ExecuteResultAsync(unitOfWork, executeAsync, static result => result.IsRight);
            }
            catch (Exception exception)
            {
                return F.Left(Error.FromException(exception, "transaction.execute"));
            }
        }

        public Task<Either<Error, Unit>> UnitOfWorkEitherAsync(Func<Task> executeAsync)
            => unitOfWork.UnitOfWorkEitherAsync(async () =>
            {
                await executeAsync();
                return Unit.Default;
            });

        public async Task<Result<T>> UnitOfWorkResultAsync<T>(
            Func<Task<Result<T>>> executeAsync)
        {
            try
            {
                return await ExecuteResultAsync(unitOfWork, executeAsync, static result => result.IsSuccess);
            }
            catch (Exception exception)
            {
                return Result<T>.Fail(exception);
            }
        }

        public Task<Result<Unit>> UnitOfWorkResultAsync(Func<Task> executeAsync)
            => unitOfWork.UnitOfWorkResultAsync(async () =>
            {
                await executeAsync();
                return Unit.Default;
            });
    }

    private static async Task<T> ExecuteResultAsync<T>(ISqlSugarUnitOfWork unitOfWork, Func<Task<T>> executeAsync,
        Func<T, bool> shouldCommit)
    {
        // A failed begin grants no ownership of any pre-existing transaction.
        await unitOfWork.BeginAsync();
        T result;
        try
        {
            result = await executeAsync();
            if (shouldCommit(result))
            {
                await unitOfWork.CommitAsync();
                return result;
            }
        }
        catch
        {
            await TryRollbackAsync(unitOfWork);
            throw;
        }
        await unitOfWork.RollbackAsync();
        return result;
    }

    private static async Task TryRollbackAsync(ISqlSugarUnitOfWork unitOfWork)
    {
        try
        {
            await unitOfWork.RollbackAsync();
        }
        catch
        {
            // A rollback failure must not replace the original business exception.
        }
    }
}
