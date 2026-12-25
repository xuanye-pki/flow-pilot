using System.Data;
using Dapper;
using FlowPilot.Modules.Methods.Application.Ports;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure.Persistence;

internal sealed class PostgresMethodsUnitOfWork(string connectionString) : IMethodsUnitOfWork
{
    public async Task<IMethodsTransaction> BeginAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default)
    {
        var connection = new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(isolationLevel, ct).ConfigureAwait(false);
            return new PostgresMethodsTransaction(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class PostgresMethodsTransaction : IMethodsTransaction
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;
        private bool _completed;
        private bool _disposed;

        public PostgresMethodsTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
            Methods = new PostgresMethodRepository(connection, transaction);
            Folders = new PostgresMethodFolderRepository(connection, transaction);
            Receipts = new PostgresMethodReceiptRepository(connection, transaction);
        }

        public IMethodRepository Methods { get; }
        public IMethodFolderRepository Folders { get; }
        public IMethodReceiptRepository Receipts { get; }

        public async Task AcquireAdvisoryLockAsync(string lockKey, CancellationToken ct = default)
        {
            await _connection.ExecuteAsync(new CommandDefinition(
                "SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0));",
                new { Key = lockKey },
                _transaction,
                cancellationToken: ct)).ConfigureAwait(false);
        }

        public async Task CommitAsync(CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await _transaction.CommitAsync(ct).ConfigureAwait(false);
            _completed = true;
        }

        public async Task RollbackAsync(CancellationToken ct = default)
        {
            if (_disposed || _completed)
            {
                return;
            }

            await _transaction.RollbackAsync(ct).ConfigureAwait(false);
            _completed = true;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (!_completed)
                {
                    await _transaction.RollbackAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or NpgsqlException)
            {
                // Ignore rollback failures on already-completed or broken transactions during dispose.
            }
            finally
            {
                await _transaction.DisposeAsync().ConfigureAwait(false);
                await _connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
