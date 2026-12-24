using Dapper;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Tests.Host;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FlowPilot.Tests.ScientificData;

[CollectionDefinition("ScientificDataPostgres", DisableParallelization = true)]
public sealed class ScientificDataPostgresCollection;

internal sealed class MutableTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public MutableTimeProvider(DateTimeOffset initialUtcNow)
    {
        _utcNow = initialUtcNow.ToUniversalTime();
    }

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void SetUtcNow(DateTimeOffset value) => _utcNow = value.ToUniversalTime();
}

internal sealed class ManagedStorageTestHost : IDisposable
{
    private static int _schemaInitialized;

    public string ConnectionString { get; }

    public string StorageRoot { get; }

    public MutableTimeProvider Clock { get; }

    private ManagedStorageTestHost(string connectionString, string storageRoot, MutableTimeProvider clock)
    {
        ConnectionString = connectionString;
        StorageRoot = storageRoot;
        Clock = clock;
    }

    public static string? TryGetTestPostgresConnectionString() =>
        Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");

    public static async Task<ManagedStorageTestHost?> TryCreateAsync(DateTimeOffset? initialUtcNow = null)
    {
        var connStr = TryGetTestPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return null;
        }

        await EnsureSchemaAppliedAsync(connStr).ConfigureAwait(false);

        var storageRoot = Path.Combine(Path.GetTempPath(), $"fp-scidata-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(storageRoot);
        var clock = new MutableTimeProvider(initialUtcNow ?? new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
        return new ManagedStorageTestHost(connStr, storageRoot, clock);
    }

    public ServiceProvider BuildServiceProvider(
        IScientificDataCommitObserver? observer = null,
        IDurableFilePublisher? publisher = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWindowsDurabilityProbe, TestVerifiedWindowsDurabilityProbe>();
        services.AddSingleton<TimeProvider>(Clock);
        if (observer is not null)
        {
            services.AddSingleton(observer);
        }

        if (publisher is not null)
        {
            services.AddSingleton(publisher);
        }

        services.AddScientificDataManagedStorage(new ManagedStorageOptions
        {
            StorageRoot = StorageRoot,
            ConnectionString = ConnectionString,
        });

        var provider = services.BuildServiceProvider();
        if (OperatingSystem.IsWindows() && publisher is null)
        {
            provider.GetRequiredService<IDurableFilePublisher>()
                .GetFormalPublicationReadinessAsync().GetAwaiter().GetResult();
        }

        return provider;
    }

    public static async Task EnsureSchemaAppliedAsync(string connectionString)
    {
        if (Volatile.Read(ref _schemaInitialized) == 1)
        {
            return;
        }

        var migrationsDir = ResolveMigrationsDirectory();
        string[] storageMigrations = ["0001_server.sql"];

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync().ConfigureAwait(false);
        if (await conn.ExecuteScalarAsync<bool>("SELECT to_regclass('scientific_data.artifacts') IS NOT NULL"))
            return;
        foreach (var migration in storageMigrations)
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDir, migration)).ConfigureAwait(false);
            await conn.ExecuteAsync(sql).ConfigureAwait(false);
        }

        Volatile.Write(ref _schemaInitialized, 1);
    }

    private static string ResolveMigrationsDirectory()
    {
        // AppContext.BaseDirectory = .../tests/ScientificData.Tests/bin/<Config>/net10.0/
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            var candidate = Path.Combine(
                dir.FullName,
                "src",
                "Hosts",
                "FlowPilot.Server",
                "Persistence",
                "Migrations");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "0001_server.sql")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Persistence/Migrations directory from test base directory.");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(StorageRoot))
            {
                Directory.Delete(StorageRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
