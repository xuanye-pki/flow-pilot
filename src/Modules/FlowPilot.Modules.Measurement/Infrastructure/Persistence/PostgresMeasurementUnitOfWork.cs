using System.Data;
using System.Data.Common;
using Dapper;
using FlowPilot.Modules.Measurement.Application.Ports;
using Npgsql;

namespace FlowPilot.Modules.Measurement.Infrastructure.Persistence;

internal sealed class PostgresMeasurementUnitOfWork : IMeasurementUnitOfWork
{
    private readonly string _connectionString;

    public PostgresMeasurementUnitOfWork(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public async Task<IMeasurementTransaction> BeginAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default)
    {
        var connection = new NpgsqlConnection(_connectionString);
        NpgsqlTransaction? transaction = null;
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            transaction = await connection.BeginTransactionAsync(isolationLevel, ct).ConfigureAwait(false);
            await connection.ExecuteAsync(
                new CommandDefinition("SET LOCAL synchronous_commit = on;", transaction: transaction, cancellationToken: ct))
                .ConfigureAwait(false);
            return new PostgresMeasurementTransaction(connection, transaction);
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

    private sealed class PostgresMeasurementTransaction : IMeasurementTransaction
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;
        private bool _completed;
        private bool _disposed;

        public PostgresMeasurementTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
            Acquisitions = new PostgresMeasurementAcquisitionRepository(connection, transaction);
        }

        public DbConnection Connection => _connection;

        public DbTransaction Transaction => _transaction;

        public IMeasurementAcquisitionRepository Acquisitions { get; }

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
