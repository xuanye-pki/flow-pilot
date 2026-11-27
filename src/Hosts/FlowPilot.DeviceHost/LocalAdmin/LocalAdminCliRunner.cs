using System.Text.Json;

namespace FlowPilot.DeviceHost.LocalAdmin;

/// <summary>
/// Thin CLI runner for `FlowPilot.DeviceHost cli query|stop`.
/// Strictly communicates ONLY with the single running managed DeviceHost via local UDS.
/// </summary>
public static class LocalAdminCliRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static string ResolveDefaultSocketPath(string? journalPath = null)
    {
        var envSocket = Environment.GetEnvironmentVariable("FLOWPILOT_DEVICEHOST_ADMIN_UDS");
        if (!string.IsNullOrWhiteSpace(envSocket))
        {
            return Path.GetFullPath(envSocket);
        }

        var effectiveJournal = !string.IsNullOrWhiteSpace(journalPath)
            ? journalPath
            : Environment.GetEnvironmentVariable("FLOWPILOT_DEVICEHOST_JOURNAL_PATH")
              ?? Path.Combine(AppContext.BaseDirectory, "data", "devicehost-journal.db");

        var dir = Path.GetDirectoryName(Path.GetFullPath(effectiveJournal)) ?? AppContext.BaseDirectory;
        return Path.Combine(dir, "devicehost-admin.sock");
    }

    public static async Task<int> RunAsync(string[] cliArgs, TextWriter stdout, TextWriter stderr)
    {
        if (cliArgs.Length == 0)
        {
            await stderr.WriteLineAsync("Usage: FlowPilot.DeviceHost cli <query|stop> [--socket <path>] [...]").ConfigureAwait(false);
            return 1;
        }

        var subcommand = cliArgs[0].ToLowerInvariant();
        string? socketPath = null;
        string? operationId = null;
        string? targetOperationId = null;
        string? stopOperationId = null;
        string? targetSessionId = null;
        string? reason = null;

        for (var i = 1; i < cliArgs.Length; i++)
        {
            var arg = cliArgs[i];
            if (arg is "--socket" && i + 1 < cliArgs.Length)
            {
                socketPath = cliArgs[++i];
            }
            else if (arg is "--operation-id" && i + 1 < cliArgs.Length)
            {
                operationId = cliArgs[++i];
            }
            else if (arg is "--target-operation-id" && i + 1 < cliArgs.Length)
            {
                targetOperationId = cliArgs[++i];
            }
            else if (arg is "--stop-operation-id" && i + 1 < cliArgs.Length)
            {
                stopOperationId = cliArgs[++i];
            }
            else if (arg is "--target-session-id" && i + 1 < cliArgs.Length)
            {
                targetSessionId = cliArgs[++i];
            }
            else if (arg is "--reason" && i + 1 < cliArgs.Length)
            {
                reason = cliArgs[++i];
            }
            else
            {
                await stderr.WriteLineAsync($"Unknown or incomplete argument '{arg}'.").ConfigureAwait(false);
                return 1;
            }
        }

        var resolvedSocket = string.IsNullOrWhiteSpace(socketPath)
            ? ResolveDefaultSocketPath()
            : Path.GetFullPath(socketPath);

        LocalAdminResponse response;
        if (subcommand == "query")
        {
            response = await LocalAdminUdsClient.QueryAsync(resolvedSocket, operationId).ConfigureAwait(false);
        }
        else if (subcommand == "stop")
        {
            if (string.IsNullOrWhiteSpace(targetOperationId))
            {
                await stderr.WriteLineAsync("Error: --target-operation-id is required for 'cli stop'.").ConfigureAwait(false);
                return 1;
            }

            var effectiveStopOpId = string.IsNullOrWhiteSpace(stopOperationId)
                ? $"cli-stop-{Guid.NewGuid():N}"
                : stopOperationId;

            response = await LocalAdminUdsClient.StopAsync(
                resolvedSocket,
                stopOperationId: effectiveStopOpId,
                targetOperationId: targetOperationId,
                targetHostSessionId: targetSessionId,
                reason: reason ?? "Local CLI emergency stop",
                origin: LocalAdminUdsClient.CaptureTechnicalOrigin($"cli {string.Join(' ', cliArgs)}")).ConfigureAwait(false);
        }
        else
        {
            await stderr.WriteLineAsync(
                $"Error: unsupported CLI subcommand '{subcommand}'. Only 'query' and 'stop' are allowed (CLI cannot start scans, clear Unknown, or connect directly to instrument/SQLite).").ConfigureAwait(false);
            return 1;
        }

        await stdout.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions)).ConfigureAwait(false);

        if (!response.Succeeded)
        {
            await stderr.WriteLineAsync($"Error [{response.ErrorCode}]: {response.ErrorMessage}").ConfigureAwait(false);
            return string.Equals(response.ErrorCode, "HOST_NOT_RUNNING", StringComparison.Ordinal) ? 2 : 3;
        }

        return 0;
    }
}
