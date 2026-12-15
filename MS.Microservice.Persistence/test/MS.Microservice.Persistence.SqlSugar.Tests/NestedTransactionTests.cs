using MS.Microservice.Core.Domain.Repository.Extensions;
using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Functional;
using MS.Microservice.Persistence.SqlSugar.DbContext;
using Microsoft.Data.Sqlite;
using SqlSugar;
using Xunit;

namespace MS.Microservice.Persistence.SqlSugar.Tests;

public sealed class NestedTransactionTests
{
    [Fact]
    public async Task FirstUseOfAScopedClientKeepsTheTransactionInTheAsyncBusinessFlow()
    {
        var connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var observer = new SqliteConnection(connectionString);
        await observer.OpenAsync();
        await using var command = observer.CreateCommand();
        command.CommandText = "CREATE TABLE TxRows (Id INTEGER PRIMARY KEY)";
        await command.ExecuteNonQueryAsync();
        using var client = new SqlSugarScope(new ConnectionConfig
        {
            ConnectionString = connectionString,
            DbType = DbType.Sqlite,
            InitKeyType = InitKeyType.Attribute
        });
        var outer = new DirectRepository(client);
        var inner = new LazyRepository(client);
        var error = new InvalidOperationException("outer failure");
        var caught = await Assert.ThrowsAsync<InvalidOperationException>(() => outer.UnitOfWorkAsync(async () =>
        {
            await Task.Yield();
            Assert.NotNull(client.Ado.Transaction);
            await outer.AddAsync(new Row { Id = 1 });
            await inner.UnitOfWorkAsync(() => inner.AddAsync(new Row { Id = 2 }));
            throw error;
        }));
        Assert.Same(error, caught);
        command.CommandText = "SELECT COUNT(*) FROM TxRows";
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OuterRollbackIncludesSuccessfulNestedRepositoryWrites(bool useScope)
    {
        using var client = Open(useScope);
        var outer = new DirectRepository(client);
        var inner = new LazyRepository(client);
        var error = new InvalidOperationException("outer failure");
        var caught = await Assert.ThrowsAsync<InvalidOperationException>(() => outer.UnitOfWorkAsync(async () =>
        {
            await outer.AddAsync(new Row { Id = 1 });
            await inner.UnitOfWorkAsync(() => inner.AddAsync(new Row { Id = 2 }));
            throw error;
        }));
        Assert.Same(error, caught);
        Assert.Empty(await outer.GetListAsync());
        Assert.Null(client.Ado.Transaction);

        await outer.UnitOfWorkAsync(async () =>
        {
            await outer.AddAsync(new Row { Id = 1 });
            var transaction = client.Ado.Transaction;
            await inner.UnitOfWorkAsync(() => inner.AddAsync(new Row { Id = 2 }));
            Assert.NotNull(transaction);
            Assert.Same(transaction, client.Ado.Transaction);
        });
        Assert.Null(client.Ado.Transaction);
        Assert.Equal(2, (await outer.GetListAsync()).Count);
    }

    [Theory]
    [InlineData("exception")]
    [InlineData("result")]
    [InlineData("either")]
    public async Task NestedFailurePreventsOuterCommitEvenWhenTheCallerContinues(string outcome)
    {
        using var client = Open();
        var outer = new DirectRepository(client);
        var inner = new LazyRepository(client);
        await Assert.ThrowsAsync<InvalidOperationException>(() => outer.UnitOfWorkAsync(async () =>
        {
            await outer.AddAsync(new Row { Id = 1 });
            if (outcome == "exception")
            {
                await Assert.ThrowsAsync<FormatException>(() => inner.UnitOfWorkAsync(async () =>
                {
                    await inner.AddAsync(new Row { Id = 2 });
                    throw new FormatException("invalid");
                }));
            }
            else if (outcome == "result")
            {
                var result = await inner.UnitOfWorkResultAsync<int>(async () =>
                {
                    await inner.AddAsync(new Row { Id = 2 });
                    return Result<int>.Fail(new FormatException("invalid"));
                });
                Assert.True(result.IsFailure);
            }
            else
            {
                var result = await inner.UnitOfWorkEitherAsync<int>(async () =>
                {
                    await inner.AddAsync(new Row { Id = 2 });
                    return (Either<Error, int>)F.Left(Error.Validation("invalid"));
                });
                Assert.True(result.IsLeft);
            }
            await outer.AddAsync(new Row { Id = 3 });
        }));
        Assert.Empty(await outer.GetListAsync());
        await outer.UnitOfWorkAsync(() => outer.AddAsync(new Row { Id = 4 }));
        Assert.Equal(4, Assert.Single(await outer.GetListAsync()).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActiveTransactionAfterFailedPhysicalCommitCanBeRepairedOrRolledBack(bool commitAfterRepair)
    {
        using var client = Open();
        client.Ado.ExecuteCommand("PRAGMA foreign_keys=ON");
        client.Ado.ExecuteCommand("CREATE TABLE Child (ParentId INTEGER REFERENCES TxRows(Id) DEFERRABLE INITIALLY DEFERRED)");
        var outer = new DirectRepository(client);
        var inner = new LazyRepository(client);
        await outer.BeginAsync();
        var transaction = client.Ado.Transaction;
        await client.Ado.ExecuteCommandAsync("INSERT INTO Child VALUES (1)");
        var failure = await Assert.ThrowsAsync<SqliteException>(() => outer.CommitAsync());
        Assert.Equal(19, failure.SqliteErrorCode);
        Assert.NotNull(transaction);
        Assert.Same(transaction, client.Ado.Transaction);

        await inner.UnitOfWorkAsync(() => inner.AddAsync(new Row { Id = 1 }));
        Assert.Same(transaction, client.Ado.Transaction);
        if (commitAfterRepair)
        {
            await outer.CommitAsync();
        }
        else
        {
            await outer.RollbackAsync();
        }
        Assert.Null(client.Ado.Transaction);
        Assert.Equal(commitAfterRepair ? 1 : 0, (await outer.GetListAsync()).Count);
        Assert.Equal(commitAfterRepair ? 1 : 0, client.Ado.GetInt("SELECT COUNT(*) FROM Child"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedBeginLeavesTheExternallyOwnedTransactionWithItsCaller(bool useResult)
    {
        using var client = Open();
        var repository = new DirectRepository(client);
        await client.Ado.BeginTranAsync();
        var transaction = client.Ado.Transaction;
        await repository.AddAsync(new Row { Id = 1 });
        var called = false;
        Task<int> Work()
        {
            called = true;
            return Task.FromResult(1);
        }
        if (useResult)
        {
            var result = await repository.UnitOfWorkResultAsync(Work);
            Assert.True(result.IsFailure);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.UnitOfWorkAsync(Work));
        }
        Assert.False(called);
        Assert.NotNull(transaction);
        Assert.Same(transaction, client.Ado.Transaction);
        await client.Ado.RollbackTranAsync();
        Assert.Empty(await repository.GetListAsync());
    }

    private static ISqlSugarClient Open(bool useScope = false)
    {
        var options = new ConnectionConfig
        {
            ConnectionString = "Data Source=:memory:",
            DbType = DbType.Sqlite,
            InitKeyType = InitKeyType.Attribute,
            IsAutoCloseConnection = false
        };
        ISqlSugarClient client = useScope ? new SqlSugarScope(options) : new SqlSugarClient(options);
        client.Ado.Open();
        client.Ado.ExecuteCommand("CREATE TABLE TxRows (Id INTEGER PRIMARY KEY)");
        return client;
    }

    private sealed class DirectRepository(ISqlSugarClient client) : BaseContext<Row>(client);
    private sealed class LazyRepository(ISqlSugarClient client) : SqlSugarDbContext<Row>(() => client);
    [SugarTable("TxRows")]
    public sealed class Row
    {
        [SugarColumn(IsPrimaryKey = true)]
        public int Id
        {
            get; set;
        }
    }
}
