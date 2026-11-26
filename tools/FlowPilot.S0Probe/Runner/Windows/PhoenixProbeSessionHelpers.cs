using System.Net.Sockets;
using System.Text;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Runner.Windows;

internal static class PhoenixProbeSessionHelpers
{
    public static readonly TimeSpan DefaultIdlePollBudget = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan CancelCleanupTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan LogoutTimeout = TimeSpan.FromSeconds(2);
    private static readonly byte[] CancelScanPassivePayload =
    [
        PhoenixCommandIds.ScanPassive.Command,
        PhoenixCommandIds.ScanPassive.SubCommand,
    ];

    public static async Task<(PhoenixLoginSource? Source, string ActiveUser)> QueryUserInfoAsync(
        PhoenixProbeClient client,
        CancellationToken cancellationToken)
    {
        var ex = await client.SendCommandAsync(PhoenixCommandIds.GetUserInfo, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!ex.Succeeded || ex.Response!.ResponseType != PhoenixResponseType.Success || ex.Response.Data.Length < 1)
        {
            return (null, string.Empty);
        }

        var source = (PhoenixLoginSource)ex.Response.Data[0];
        var user = ex.Response.Data.Length > 1
            ? Encoding.UTF8.GetString(ex.Response.Data.AsSpan(1)).TrimEnd('\0')
            : string.Empty;
        return (source, user);
    }

    public static async Task<PhoenixSystemState?> QuerySystemStateAsync(
        PhoenixProbeClient client,
        CancellationToken cancellationToken)
    {
        var ex = await client.SendCommandAsync(PhoenixCommandIds.GetSysState, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!ex.Succeeded || ex.Response!.ResponseType != PhoenixResponseType.Success || ex.Response.Data.Length < 5)
        {
            return null;
        }

        return (PhoenixSystemState)ex.Response.Data[0];
    }

    public static async Task<PhoenixSystemState?> PollSystemIdleAsync(
        PhoenixProbeClient client,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        TimeSpan? budget = null)
    {
        var deadline = timeProvider.GetUtcNow() + (budget ?? DefaultIdlePollBudget);
        PhoenixSystemState? lastState = null;

        while (true)
        {
            if (!client.IsConnected)
            {
                return lastState;
            }

            var state = await QuerySystemStateAsync(client, cancellationToken).ConfigureAwait(false);
            if (state.HasValue)
            {
                lastState = state.Value;
                if (lastState == PhoenixSystemState.Idle)
                {
                    return lastState;
                }
            }

            if (timeProvider.GetUtcNow() >= deadline)
            {
                return lastState;
            }

            await Task.Delay(IdlePollInterval, timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task TryCancelPassiveScanAsync(PhoenixProbeClient client)
    {
        try
        {
            await client.SendCommandMultiResponseAsync(
                PhoenixCommandIds.CancelStop,
                CancelScanPassivePayload,
                timeout: CancelCleanupTimeout,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public static async Task<bool> TryLogoutAsync(
        PhoenixProbeClient client,
        S0ProbeOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            var logoutPayload = PhoenixPayloadCodec.EncodeLoginRequest(
                PhoenixLoginType.Logout,
                options.AuthKey,
                options.UserName);
            var logoutEx = await client.SendCommandAsync(
                PhoenixCommandIds.UserLogin,
                logoutPayload,
                timeout: LogoutTimeout,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return logoutEx.Succeeded && logoutEx.Response!.ResponseType == PhoenixResponseType.Success;
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }
}
