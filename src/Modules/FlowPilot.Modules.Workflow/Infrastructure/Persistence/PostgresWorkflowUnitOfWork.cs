using System.Data;
using System.Data.Common;
using Dapper;
using FlowPilot.Modules.Workflow.Application.Ports;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure.Persistence;

internal sealed class PostgresWorkflowUnitOfWork(string connectionString) : IWorkflowUnitOfWork
{
    public async Task<IWorkflowTransaction> BeginAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        bool durableCommit = false,
        CancellationToken ct = default)
    {
        var connection = new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(isolationLevel, ct).ConfigureAwait(false);
            try
            {
                if (durableCommit)
                {
                    await connection.ExecuteAsync(new CommandDefinition(
                        "SET LOCAL synchronous_commit = on;",
                        transaction: transaction,
                        cancellationToken: ct)).ConfigureAwait(false);
                }

                return new PostgresWorkflowTransaction(connection, transaction);
            }
            catch
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class PostgresWorkflowTransaction : IWorkflowTransaction
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;
        private bool _completed;
        private bool _disposed;

        public PostgresWorkflowTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
            Definitions = new PostgresWorkflowDefinitionRepository(connection, transaction);
            Runs = new PostgresWorkflowRunRepository(connection, transaction);
        }

        public DbTransaction DbTransaction => _transaction;
        public IWorkflowDefinitionRepository Definitions { get; }
        public IWorkflowRunRepository Runs { get; }

        public async Task AcquireAdvisoryLockSharedAsync(string lockKey, CancellationToken ct = default)
        {
            await _connection.ExecuteAsync(new CommandDefinition(
                "SELECT pg_advisory_xact_lock_shared(hashtextextended(@Key, 0));",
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
