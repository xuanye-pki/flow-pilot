using System.Data;
using System.Data.Common;
using Dapper;
using FlowPilot.Modules.Instruments.Application.Ports;
using Npgsql;

namespace FlowPilot.Modules.Instruments.Infrastructure.Persistence;

internal sealed class PostgresInstrumentUnitOfWork : IInstrumentUnitOfWork
{
    private readonly string _connectionString;

    public PostgresInstrumentUnitOfWork(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public async Task<IInstrumentTransaction> BeginAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(_connectionString);
        NpgsqlTransaction? transaction = null;
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            transaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
            await connection.ExecuteAsync(
                new CommandDefinition(
                    "SET LOCAL synchronous_commit = on;",
                    transaction: transaction,
                    cancellationToken: cancellationToken))
                .ConfigureAwait(false);
            return new OwnerInstrumentTransaction(connection, transaction);
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public IInstrumentTransaction Enlist(DbConnection connection, DbTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        return new EnlistedInstrumentTransaction(connection, transaction);
    }

    private sealed class OwnerInstrumentTransaction : IInstrumentTransaction
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;
        private bool _completed;
        private bool _disposed;

        public OwnerInstrumentTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
            Runtime = new PostgresInstrumentRuntimeRepository(connection, transaction);
            Registrations = new PostgresInstrumentRegistrationRepository(connection, transaction);
        }

        public IInstrumentRuntimeRepository Runtime { get; }

        public IInstrumentRegistrationRepository Registrations { get; }

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _completed = true;
        }

        public async Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed || _completed)
            {
                return;
            }

            await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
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

    private sealed class EnlistedInstrumentTransaction : IInstrumentTransaction
    {
        public EnlistedInstrumentTransaction(DbConnection connection, DbTransaction transaction)
        {
            Runtime = new PostgresInstrumentRuntimeRepository(connection, transaction);
            Registrations = new PostgresInstrumentRegistrationRepository(connection, transaction);
        }

        public IInstrumentRuntimeRepository Runtime { get; }

        public IInstrumentRegistrationRepository Registrations { get; }

        public Task CommitAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                "Cannot commit a caller-owned transaction enlisted via IInstrumentUnitOfWork.Enlist.");

        public Task RollbackAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                "Cannot roll back a caller-owned transaction enlisted via IInstrumentUnitOfWork.Enlist.");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
