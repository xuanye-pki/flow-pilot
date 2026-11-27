using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FlowPilot.DeviceHost.LocalAdmin;

/// <summary>
/// Local-only UDS client used by the DeviceHost CLI.
/// NEVER connects to the instrument directly, NEVER opens SQLite, and NEVER uses TCP.
/// </summary>
public static class LocalAdminUdsClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static Task<LocalAdminResponse> QueryAsync(
        string socketPath,
        string? operationId = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
        => SendAsync(socketPath, new LocalAdminRequest(Action: "query", OperationId: operationId), timeout, cancellationToken);

    public static Task<LocalAdminResponse> StopAsync(
        string socketPath,
        string stopOperationId,
        string targetOperationId,
        string? targetHostSessionId = null,
        string? reason = null,
        LocalAdminTechnicalOrigin? origin = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            socketPath,
            new LocalAdminRequest(
                Action: "stop",
                StopOperationId: stopOperationId,
                TargetOperationId: targetOperationId,
                TargetHostSessionId: targetHostSessionId,
                Reason: reason ?? "Local CLI safe stop",
                TechnicalOrigin: origin ?? CaptureTechnicalOrigin("cli stop")),
            timeout,
            cancellationToken);

    public static async Task<LocalAdminResponse> SendAsync(
        string socketPath,
        LocalAdminRequest request,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);
        ArgumentNullException.ThrowIfNull(request);

        var fullPath = Path.GetFullPath(socketPath);
        if (!File.Exists(fullPath))
        {
            return new LocalAdminResponse(
                Succeeded: false,
                ErrorCode: "HOST_NOT_RUNNING",
                ErrorMessage: $"Managed DeviceHost local admin UDS endpoint not found at '{fullPath}'. Is FlowPilot.DeviceHost running?");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(5));

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(fullPath), cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
        {
            return new LocalAdminResponse(
                Succeeded: false,
                ErrorCode: "HOST_NOT_RUNNING",
                ErrorMessage: $"Unable to connect to managed DeviceHost at '{fullPath}': {ex.Message}");
        }

        await using var stream = new NetworkStream(socket, ownsSocket: false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true);

        var json = JsonSerializer.Serialize(request, JsonOptions);
        await writer.WriteLineAsync(json.AsMemory(), cts.Token).ConfigureAwait(false);
        await writer.FlushAsync(cts.Token).ConfigureAwait(false);

        var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(line))
        {
            return new LocalAdminResponse(
                Succeeded: false,
                ErrorCode: "EMPTY_RESPONSE",
                ErrorMessage: "Managed DeviceHost closed the local admin UDS connection without a response.");
        }

        return JsonSerializer.Deserialize<LocalAdminResponse>(line, JsonOptions)
            ?? new LocalAdminResponse(false, "INVALID_RESPONSE", "Failed to deserialize response from DeviceHost.");
    }

    public static LocalAdminTechnicalOrigin CaptureTechnicalOrigin(string cliCommand) =>
        new(
            LocalUser: Environment.UserName,
            CallerPid: Environment.ProcessId,
            MachineName: Environment.MachineName,
            CliCommand: cliCommand,
            TimestampUtc: DateTimeOffset.UtcNow);
}
