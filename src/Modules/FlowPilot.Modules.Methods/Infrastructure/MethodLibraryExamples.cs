using Dapper;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Infrastructure;
using Npgsql;

namespace FlowPilot.Modules.Methods;

/// <summary>Creates the optional development catalog without publishing methods.</summary>
public static class MethodLibraryExamples
{
    private const int SeedVersion = 1;
    private const string Description = "Development example. Edit or discard; not a validated operating method.";

    private sealed record Folder(int Id, int? Parent, string Name);
    private sealed record State(bool FoldersCreated, bool DraftsSeeded);

    // Keep the fixed reference's three example branches out of the user's root folders.
    private static readonly Folder[] Folders =
    [
        new(1, null, "Examples"),
        new(2, 1, "QC Routine"),
        new(3, 2, "Pharmacopoeia (USP & EP)"),
        new(4, 3, "API Identification"),
        new(5, 3, "Photometric Validation"),
        new(6, 2, "In-Process Control"),
        new(7, 1, "Nucleic Acid & Protein"),
        new(8, 7, "Nucleic Acids"),
        new(9, 8, "dsDNA & Purity"),
        new(10, 8, "Oligo & Melting (Tm)"),
        new(11, 7, "Protein Assays"),
        new(12, 1, "Stability & R&D"),
        new(13, 12, "Enzyme Kinetics"),
        new(14, 12, "Forced Degradation"),
    ];

    private static Guid SeedId(short domain, int index) =>
        new(0x35121025, domain, 0x4065, 0x8e, 0x61, 0, 0, 0, 0, 0, checked((byte)index));

    public static async Task<bool> SeedAsync(string connectionString, IWavelengthScanMethods methods,
        bool includeDrafts, CancellationToken ct = default)
    {
        // Hold a DB-scoped seed lock even when ordinary method creation opens another connection.
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        settings.SearchPath ??= "methods";
        await using var connection = new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_lock(hashtextextended('methods.example-data.v1', 0));", cancellationToken: ct));

        var state = await connection.QuerySingleOrDefaultAsync<State>(new CommandDefinition("""
            SELECT folders_created AS FoldersCreated, drafts_seeded AS DraftsSeeded
            FROM method_library_examples WHERE seed_version = @SeedVersion;
            """, new { SeedVersion }, cancellationToken: ct));

        if (state is null)
        {
            var created = await CreateFoldersAsync(connection, ct);
            state = new(created, false);
        }

        if (!state.FoldersCreated || !includeDrafts || state.DraftsSeeded)
            return state.FoldersCreated;

        var current = (await methods.ListFoldersAsync(ct)).ToDictionary(folder => folder.FolderId);
        // Never fill a branch that users moved, renamed, or removed before upgrading to this mode.
        var available = new HashSet<int>();
        foreach (var folder in Folders)
        {
            var parentId = folder.Parent is { } parent ? SeedId(1, parent) : (Guid?)null;
            if ((folder.Parent is null || available.Contains(folder.Parent.Value)) &&
                current.TryGetValue(SeedId(1, folder.Id), out var actual) &&
                actual.ParentFolderId == parentId && actual.Name == folder.Name)
                available.Add(folder.Id);
        }

        foreach (var (folder, request) in DraftRequests())
        {
            if (!available.Contains(folder))
                continue;

            // Do not add another example if a user already authored a draft under that name here.
            if (await connection.QuerySingleAsync<bool>(new CommandDefinition("""
                SELECT EXISTS (SELECT 1 FROM wavelength_scan_methods
                    WHERE folder_id = @FolderId AND lower(name) = lower(@Name));
                """, new { request.FolderId, request.Name }, cancellationToken: ct)))
                continue;

            var result = await methods.CreateAsync(request, ct);
            if (result.Method is null)
            {
                var reason = result.Conflict?.Code ?? result.Issues?.FirstOrDefault()?.Code ?? "RequestConflict";
                throw new InvalidOperationException($"Example draft '{request.Name}' was not created: {reason}.");
            }
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE method_library_examples SET drafts_seeded = true WHERE seed_version = @SeedVersion;
            """, new { SeedVersion }, cancellationToken: ct));
        return true;
    }

    private static async Task<bool> CreateFoldersAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTransactionAsync(ct);

        async Task<int> InsertAsync(Folder folder, string onConflict)
        {
            if (!PostgresWavelengthScanMethods.IsValidFolderName(folder.Name))
                throw new InvalidOperationException($"Invalid example folder '{folder.Name}'.");
            return await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO method_folders (folder_id, parent_folder_id, name) VALUES (@Id, @ParentId, @Name) " + onConflict,
                new
                {
                    Id = SeedId(1, folder.Id),
                    ParentId = folder.Parent is { } parent ? SeedId(1, parent) : (Guid?)null,
                    folder.Name,
                }, transaction, cancellationToken: ct));
        }

        // A same-name root belongs to the user, not this initializer.
        var created = await InsertAsync(Folders[0], "ON CONFLICT DO NOTHING;") == 1;
        if (created)
        {
            foreach (var folder in Folders.Skip(1))
                await InsertAsync(folder, ";");
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO method_library_examples (seed_version, folders_created)
            VALUES (@SeedVersion, @created);
            """, new { SeedVersion, created }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return created;
    }

    private static IEnumerable<(int Folder, CreateMethodDraftRequest Request)> DraftRequests()
    {
        static (int, CreateMethodDraftRequest) Draft(int id, int folder, string name, MethodConfiguration config) =>
            (folder, new(SeedId(2, id), $"[Example] {name}", config, Description, SeedId(1, folder)));

        yield return Draft(1, 4, "Pharma_API_UVScan",
            new ScanMethodConfiguration(1, "Lambda 365", ReferenceAcquisition: new(190, 600, .5m, 240, "Absorbance", 1, true, true, 319.2m)));

        yield return Draft(2, 9, "DNA_260_ScanningQuant",
            new ScanningQuantMethodConfiguration(1, "Lambda 365+", new(200, 400, 1, 480), 260,
                new("dsDNA", "ng/µL", "Wavelength", "260", null, "None", null, null)));

        var analytical = SeedId(3, 1);
        var baseline = SeedId(3, 2);
        yield return Draft(3, 11, "Protein_BCA_562",
            new WavelengthQuantMethodConfiguration(1, "Lambda 365+", [new(analytical, 562), new(baseline, 650)], analytical,
                new("BSA Protein", "mg/mL", "Wavelength", "OnePoint", null, baseline, null)));

        yield return Draft(4, 5, "Photometric_Accuracy_235_257_313_350nm",
            new WavelengthProgramMethodConfiguration(1, "Lambda 365+",
                new[] { 235, 257, 313, 350 }.Select((nm, index) => new MethodWavelength(SeedId(3, index + 3), nm)).ToArray()));

        yield return Draft(5, 13, "Enzyme_Kinetics_340nm",
            new TimeDriveMethodConfiguration(1, "Lambda 35 Peak", 340, 600, 10, .5m, "s", new("Slope", 0, 60)));

        yield return Draft(6, 10, "Oligo_Tm_Ramp_260",
            new ThermalDenaturationMethodConfiguration(1, "Lambda 365+", 260,
                [new(SeedId(4, 1), 95, 1, 0, 25, 1, .2m, 0, 1)]));
    }
}
