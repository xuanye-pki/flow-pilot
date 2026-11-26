using System.Globalization;
using System.Runtime.InteropServices;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Runner;

namespace FlowPilot.S0Probe.Cli;

public static class Program
{
    public const int ExitPassed = 0;
    public const int ExitFailed = 1;
    public const int ExitInvalidArguments = 2;
    public const int ExitInterrupted = 130;

    public static async Task<int> Main(string[] args)
    {
        using var shutdownCts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            shutdownCts.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;

        using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            shutdownCts.Cancel();
        });

        try
        {
            return await RunAsync(args, Console.Out, Console.Error, shutdownCts.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!TryParseArguments(args, out var showHelp, out var options, out var parseError))
        {
            await stderr.WriteLineAsync($"Error: {parseError}").ConfigureAwait(false);
            await stderr.WriteLineAsync("Run with --help for usage.").ConfigureAwait(false);
            return ExitInvalidArguments;
        }

        if (showHelp)
        {
            await stdout.WriteLineAsync(HelpText).ConfigureAwait(false);
            return ExitPassed;
        }

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options!, cancellationToken).ConfigureAwait(false);

        await stdout.WriteLineAsync($"S0 Probe Run ID : {result.Summary.RunId}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"Target Type     : {result.Summary.TargetType}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"Endpoint        : {result.Summary.Endpoint}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"Outcome         : {result.OverallOutcome}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"Frames JSONL    : {result.FramesJsonlPath}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"Summary JSON    : {result.SummaryJsonPath}").ConfigureAwait(false);
        await stdout.WriteLineAsync($"Summary Markdown: {result.SummaryMarkdownPath}").ConfigureAwait(false);

        return result.OverallOutcome switch
        {
            ProbeOverallOutcome.Passed => ExitPassed,
            ProbeOverallOutcome.Aborted => ExitInterrupted,
            _ => ExitFailed,
        };
    }

    private static bool TryParseArguments(
        string[] args,
        out bool showHelp,
        out S0ProbeOptions? options,
        out string? error)
    {
        showHelp = false;
        options = null;
        error = null;

        var defaults = new S0ProbeOptions();
        var host = defaults.Host;
        var port = defaults.Port;
        var targetType = defaults.TargetType;
        var operatorName = defaults.OperatorName;
        var userName = defaults.UserName;
        var authKey = defaults.AuthKey;
        var startNm = defaults.StartWavelengthNm;
        var endNm = defaults.EndWavelengthNm;
        var intervalNm = defaults.IntervalNm;
        double? wavelengthToleranceNm = defaults.WavelengthResidualToleranceNm;
        var scanSpeed = defaults.ScanSpeed;
        var commandTimeoutMs = (int)defaults.CommandTimeout.TotalMilliseconds;
        var scanTimeoutSec = (int)defaults.ScanTimeout.TotalSeconds;
        var reconnectDelayMs = (int)defaults.ReconnectDelay.TotalMilliseconds;
        var reconnectLoginRetries = defaults.ReconnectLoginMaxAttempts;
        var reconnectLoginRetryMs = (int)defaults.ReconnectLoginRetryInterval.TotalMilliseconds;
        var windows = defaults.Windows;
        var outputDir = defaults.OutputDirectory;
        float? w3aStartNm = defaults.W3aStartWavelengthNm;
        float? w3aEndNm = defaults.W3aEndWavelengthNm;
        float? w3aIntervalNm = defaults.W3aIntervalNm;
        float? w3bStartNm = defaults.W3bStartWavelengthNm;
        float? w3bEndNm = defaults.W3bEndWavelengthNm;
        float? w3bIntervalNm = defaults.W3bIntervalNm;
        var enableW3c = defaults.EnableW3cLateStop;
        int? w3CancelTimeoutMs = null;
        var w3DrainTimeoutMs = (int)defaults.W3DrainTimeout.TotalMilliseconds;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                showHelp = true;
                return true;
            }

            if (arg == "--enable-w3c")
            {
                enableW3c = true;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                error = $"Option '{arg}' requires a value (or is unrecognized).";
                return false;
            }

            var value = args[++i];
            switch (arg)
            {
                case "--host":
                    host = value;
                    break;
                case "--port":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out port))
                    {
                        error = $"Invalid --port value '{value}'.";
                        return false;
                    }

                    break;
                case "--endpoint":
                    if (!TryParseEndpoint(value, out host, out port))
                    {
                        error = $"Invalid --endpoint value '{value}'. Expected host:port.";
                        return false;
                    }

                    break;
                case "--target":
                    if (!TryParseTarget(value, out targetType))
                    {
                        error = $"Invalid --target value '{value}'. Expected simulator or real.";
                        return false;
                    }

                    break;
                case "--operator":
                    operatorName = value;
                    break;
                case "--user":
                    userName = value;
                    break;
                case "--auth-key":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out authKey))
                    {
                        error = $"Invalid --auth-key value '{value}'.";
                        return false;
                    }

                    break;
                case "--start-nm":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out startNm))
                    {
                        error = $"Invalid --start-nm value '{value}'.";
                        return false;
                    }

                    break;
                case "--end-nm":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out endNm))
                    {
                        error = $"Invalid --end-nm value '{value}'.";
                        return false;
                    }

                    break;
                case "--interval-nm":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out intervalNm))
                    {
                        error = $"Invalid --interval-nm value '{value}'.";
                        return false;
                    }

                    break;
                case "--wavelength-tolerance-nm":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedWavelengthTolerance))
                    {
                        error = $"Invalid --wavelength-tolerance-nm value '{value}'.";
                        return false;
                    }

                    wavelengthToleranceNm = parsedWavelengthTolerance;
                    break;
                case "--scan-speed":
                    if (!TryParseScanSpeed(value, out var parsedSpeed))
                    {
                        error = $"Invalid --scan-speed value '{value}'.";
                        return false;
                    }

                    scanSpeed = parsedSpeed;
                    break;
                case "--timeout-ms":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out commandTimeoutMs))
                    {
                        error = $"Invalid --timeout-ms value '{value}'.";
                        return false;
                    }

                    break;
                case "--scan-timeout-sec":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out scanTimeoutSec))
                    {
                        error = $"Invalid --scan-timeout-sec value '{value}'.";
                        return false;
                    }

                    break;
                case "--reconnect-delay-ms":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out reconnectDelayMs))
                    {
                        error = $"Invalid --reconnect-delay-ms value '{value}'.";
                        return false;
                    }

                    break;
                case "--reconnect-login-retries":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out reconnectLoginRetries))
                    {
                        error = $"Invalid --reconnect-login-retries value '{value}'.";
                        return false;
                    }

                    break;
                case "--reconnect-login-retry-ms":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out reconnectLoginRetryMs))
                    {
                        error = $"Invalid --reconnect-login-retry-ms value '{value}'.";
                        return false;
                    }

                    break;
                case "--windows":
                    windows = value
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToArray();
                    break;
                case "--output-dir":
                    outputDir = value;
                    break;
                case "--w3a-start-nm":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedW3aStart))
                    {
                        error = $"Invalid --w3a-start-nm value '{value}'.";
                        return false;
                    }

                    w3aStartNm = parsedW3aStart;
                    break;
                case "--w3a-end-nm":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedW3aEnd))
                    {
                        error = $"Invalid --w3a-end-nm value '{value}'.";
                        return false;
                    }

                    w3aEndNm = parsedW3aEnd;
                    break;
                case "--w3a-interval-nm":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedW3aInterval))
                    {
                        error = $"Invalid --w3a-interval-nm value '{value}'.";
                        return false;
                    }

                    w3aIntervalNm = parsedW3aInterval;
                    break;
                case "--w3b-start-nm":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedW3bStart))
                    {
                        error = $"Invalid --w3b-start-nm value '{value}'.";
                        return false;
                    }

                    w3bStartNm = parsedW3bStart;
                    break;
                case "--w3b-end-nm":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedW3bEnd))
                    {
                        error = $"Invalid --w3b-end-nm value '{value}'.";
                        return false;
                    }

                    w3bEndNm = parsedW3bEnd;
                    break;
                case "--w3b-interval-nm":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedW3bInterval))
                    {
                        error = $"Invalid --w3b-interval-nm value '{value}'.";
                        return false;
                    }

                    w3bIntervalNm = parsedW3bInterval;
                    break;
                case "--w3-cancel-timeout-ms":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedW3CancelTimeoutMs))
                    {
                        error = $"Invalid --w3-cancel-timeout-ms value '{value}'.";
                        return false;
                    }

                    w3CancelTimeoutMs = parsedW3CancelTimeoutMs;
                    break;
                case "--w3-drain-timeout-ms":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out w3DrainTimeoutMs))
                    {
                        error = $"Invalid --w3-drain-timeout-ms value '{value}'.";
                        return false;
                    }

                    break;
                default:
                    error = $"Unknown option '{arg}'.";
                    return false;
            }
        }

        var candidate = new S0ProbeOptions
        {
            Host = host,
            Port = port,
            TargetType = targetType,
            OperatorName = operatorName,
            UserName = userName,
            AuthKey = authKey,
            StartWavelengthNm = startNm,
            EndWavelengthNm = endNm,
            IntervalNm = intervalNm,
            WavelengthResidualToleranceNm = wavelengthToleranceNm,
            ScanSpeed = scanSpeed,
            CommandTimeout = TimeSpan.FromMilliseconds(commandTimeoutMs),
            ScanTimeout = TimeSpan.FromSeconds(scanTimeoutSec),
            ReconnectDelay = TimeSpan.FromMilliseconds(reconnectDelayMs),
            ReconnectLoginMaxAttempts = reconnectLoginRetries,
            ReconnectLoginRetryInterval = TimeSpan.FromMilliseconds(reconnectLoginRetryMs),
            Windows = windows,
            OutputDirectory = outputDir,
            W3aStartWavelengthNm = w3aStartNm,
            W3aEndWavelengthNm = w3aEndNm,
            W3aIntervalNm = w3aIntervalNm,
            W3bStartWavelengthNm = w3bStartNm,
            W3bEndWavelengthNm = w3bEndNm,
            W3bIntervalNm = w3bIntervalNm,
            EnableW3cLateStop = enableW3c,
            W3CancelTimeout = w3CancelTimeoutMs.HasValue ? TimeSpan.FromMilliseconds(w3CancelTimeoutMs.Value) : null,
            W3DrainTimeout = TimeSpan.FromMilliseconds(w3DrainTimeoutMs),
        };

        try
        {
            candidate.Validate();
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }

        options = candidate;
        return true;
    }

    private static bool TryParseEndpoint(string value, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        var colon = value.LastIndexOf(':');
        if (colon <= 0 || colon == value.Length - 1)
        {
            return false;
        }

        host = value[..colon];
        return int.TryParse(value[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out port);
    }

    private static bool TryParseTarget(string value, out ProbeTargetType targetType)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "simulator" or "sim":
                targetType = ProbeTargetType.Simulator;
                return true;
            case "real" or "real-hardware" or "realhardware" or "hardware":
                targetType = ProbeTargetType.RealHardware;
                return true;
            default:
                targetType = default;
                return false;
        }
    }

    private static bool TryParseScanSpeed(string value, out PhoenixScanSpeed speed)
    {
        if (Enum.TryParse(value, ignoreCase: true, out speed) && Enum.IsDefined(speed))
        {
            return true;
        }

        switch (value.Trim())
        {
            case "7.5": speed = PhoenixScanSpeed.Speed7_5; return true;
            case "15": speed = PhoenixScanSpeed.Speed15; return true;
            case "30": speed = PhoenixScanSpeed.Speed30; return true;
            case "60": speed = PhoenixScanSpeed.Speed60; return true;
            case "120": speed = PhoenixScanSpeed.Speed120; return true;
            case "240": speed = PhoenixScanSpeed.Speed240; return true;
            case "300": speed = PhoenixScanSpeed.Speed300; return true;
            case "480": speed = PhoenixScanSpeed.Speed480; return true;
            case "960": speed = PhoenixScanSpeed.Speed960; return true;
            case "1920": speed = PhoenixScanSpeed.Speed1920; return true;
            case "2880": speed = PhoenixScanSpeed.Speed2880; return true;
            default:
                speed = default;
                return false;
        }
    }

    private const string HelpText =
        """
        FlowPilot.S0Probe.Cli - Cross-platform PhoenixProtocol S0 verification probe

        Options:
          --endpoint <host:port>      Target TCP host:port (alternative to --host and --port)
          --host <host>               Target hostname or IP (default: 127.0.0.1)
          --port <port>               Target TCP port (default: 7000)
          --target <simulator|real>   Target type recorded in evidence reports (default: simulator)
          --operator <name>           Operator name recorded in evidence reports (default: current OS user)
          --user <name>               Phoenix UserLogin username (default: s0-probe)
          --auth-key <int>            Phoenix UserLogin auth key (default: 1234)
          --start-nm <float>          Scan start wavelength in nm, descending (default: 600)
          --end-nm <float>            Scan end wavelength in nm (default: 400)
          --interval-nm <float>       Wavelength step interval in nm (default: 1)
          --wavelength-tolerance-nm <double>  Max allowed wavelength residual in nm (default: 0.001 simulator, 0.05 real)
          --scan-speed <speed>        Optional scan speed (e.g. 480, 960, Speed480)
          --timeout-ms <int>               Per-command timeout in milliseconds (default: 5000)
          --scan-timeout-sec <int>         Overall passive scan timeout in seconds (default: 180)
          --reconnect-delay-ms <int>       W4 wait delay before TCP reconnect in milliseconds (default: 200)
          --reconnect-login-retries <int>  W4 max bounded UserLogin attempts after reconnect (default: 5)
          --reconnect-login-retry-ms <int> W4 delay between reconnect UserLogin retries in milliseconds (default: 250)
          --windows <list>                 Comma-separated windows to run (supported: W1, W2, W3, W4, W5; default: W1)
          --w3a-start-nm <float>           W3a long-range start wavelength in nm (default: --start-nm)
          --w3a-end-nm <float>             W3a long-range end wavelength in nm (default: --end-nm)
          --w3a-interval-nm <float>        W3a step interval in nm (default: --interval-nm)
          --w3b-start-nm <float>           W3b narrow-range start wavelength in nm (default: --start-nm)
          --w3b-end-nm <float>             W3b narrow-range end wavelength in nm (default: narrow 6-point span)
          --w3b-interval-nm <float>        W3b step interval in nm (default: --interval-nm)
          --enable-w3c                     Enable optional W3c late-stop disconnect isolation sub-scenario
          --w3-cancel-timeout-ms <ms>      W3 CancelStop wait timeout in ms (default: --timeout-ms)
          --w3-drain-timeout-ms <ms>       W3 bounded passive-read drain timeout in ms (default: 5000)
          --output-dir <dir>          Root directory for timestamped evidence archive (default: ./s0-probe-artifacts)
          -h, --help                  Show this help message

        Exit Codes:
          0   All requested windows passed cleanly
          1   One or more windows failed or transport/runtime error occurred
          2   Invalid CLI arguments
          130 Interrupted by Ctrl+C (SIGINT / SIGTERM); partial evidence flushed
        """;
}
