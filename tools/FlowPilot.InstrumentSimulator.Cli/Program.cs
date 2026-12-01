using System.Net;
using System.Runtime.InteropServices;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Spectra;

namespace FlowPilot.InstrumentSimulator.Cli;

public static class Program
{
    public static async Task Main(string[] args)
    {
        var cliOptions = CliArguments.Parse(args);
        if (cliOptions.ShowHelp)
        {
            CliArguments.PrintHelp();
            return;
        }

        var spectrumSource = cliOptions.CreateSpectrumSource();

        var workstationOptions = cliOptions.ToWorkstationOptions();

        await using var workstation = new SimulatedWorkstation(workstationOptions, spectrumSource);

        if (!string.IsNullOrWhiteSpace(cliOptions.StateFilePath))
        {
            workstation.Mainboard.State.LoadSnapshotIfExists(cliOptions.StateFilePath);
            if (workstation.AutoSampler is not null)
            {
                workstation.AutoSampler.State.LoadSnapshotIfExists(cliOptions.StateFilePath + ".autosampler.json");
            }
        }

        using var shutdownCts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdownCts.Cancel();
        };

        using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            shutdownCts.Cancel();
        });

        workstation.Start();

        Console.WriteLine(
            $"Phoenix virtual instrument listening on {workstation.Mainboard.Endpoint} " +
            $"(profile={cliOptions.HardwareProfile}, accessory={workstation.AttachedAccessory}, clearPassiveBufferOnDisconnect={cliOptions.ClearPassiveBufferOnDisconnect})");
        if (workstation.AutoSampler is not null)
        {
            Console.WriteLine($"Legacy AutoSampler listening on {workstation.AutoSampler.Endpoint}");
        }

        try
        {
            await Task.Delay(Timeout.Infinite, shutdownCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        if (!string.IsNullOrWhiteSpace(cliOptions.StateFilePath))
        {
            workstation.Mainboard.State.SaveSnapshot(cliOptions.StateFilePath);
            if (workstation.AutoSampler is not null)
            {
                workstation.AutoSampler.State.SaveSnapshot(cliOptions.StateFilePath + ".autosampler.json");
            }
        }

        Console.WriteLine("Simulator stopped.");
    }
}

public sealed class CliArguments
{
    public bool ShowHelp { get; private set; }
    public IPAddress BindAddress { get; private set; } = IPAddress.Loopback;
    public int Port { get; private set; } = 7000;
    public AttachedAccessoryMode AccessoryMode { get; private set; } = AttachedAccessoryMode.None;
    public int AutoSamplerPort { get; private set; } = 7001;
    public bool IgnoreScanSpeed { get; private set; }
    public bool PreCalibrated { get; private set; }
    public SimulatorHardwareProfile HardwareProfile { get; private set; } = SimulatorHardwareProfile.DeterministicDefault;
    public bool ClearPassiveBufferOnDisconnect { get; private set; } = true;
    public bool ChiantiReplay { get; private set; }
    public SignalJitterMode JitterMode { get; private set; } = SignalJitterMode.None;
    public int RandomSeed { get; private set; } = 42;
    public string? FixturesDirectory { get; private set; }
    public string? SpectrumFilePath { get; private set; }
    public string? StateFilePath { get; private set; }

    public InMemorySpectrumSource CreateSpectrumSource()
    {
        if (ChiantiReplay)
        {
            return new(InMemorySpectrumSource.LoadFromCsv(Path.Combine(AppContext.BaseDirectory, "chianti-1.csv")));
        }

        var spectrumSource = new InMemorySpectrumSource();
        if (SpectrumFilePath is not null)
        {
            spectrumSource.SetDefault(InMemorySpectrumSource.LoadFromCsv(SpectrumFilePath));
        }

        if (!string.IsNullOrWhiteSpace(FixturesDirectory) && Directory.Exists(FixturesDirectory))
        {
            foreach (var csvFile in Directory.EnumerateFiles(FixturesDirectory, "*.csv"))
            {
                var spectrum = InMemorySpectrumSource.LoadFromCsv(csvFile);
                spectrumSource.Register(spectrum.Name, spectrum);
            }
        }

        return spectrumSource;
    }

    public SimulatedWorkstationOptions ToWorkstationOptions()
    {
        var mainboard = new PhoenixInstrumentOptions
        {
            BindAddress = BindAddress,
            Port = Port,
            IgnoreScanSpeed = IgnoreScanSpeed,
            JitterMode = JitterMode,
            RandomSeed = RandomSeed,
            InitialPowerOnCalibrated = PreCalibrated,
        }.ApplyHardwareProfile(HardwareProfile);

        mainboard.ClearPassiveBufferOnDisconnect = ClearPassiveBufferOnDisconnect;
        if (ChiantiReplay)
        {
            mainboard.SerialNumber = "SIM-CHIANTI-0001";
        }

        return new SimulatedWorkstationOptions
        {
            AttachedAccessory = AccessoryMode,
            Mainboard = mainboard,
            AutoSampler = AccessoryMode == AttachedAccessoryMode.LegacyAutoSampler
                ? new AutoSamplerOptions
                {
                    BindAddress = BindAddress,
                    Port = AutoSamplerPort,
                }
                : null,
        };
    }

    public static CliArguments Parse(string[] args)
    {
        var result = new CliArguments();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var next = i + 1 < args.Length ? args[i + 1] : null;
            switch (arg)
            {
                case "--help" or "-h":
                    result.ShowHelp = true;
                    return result;
                case "--bind" when next is not null:
                    result.BindAddress = IPAddress.Parse(next);
                    i++;
                    break;
                case "--port" when next is not null:
                    result.Port = int.Parse(next, System.Globalization.CultureInfo.InvariantCulture);
                    i++;
                    break;
                case "--accessory" when next is not null:
                    result.AccessoryMode = next.ToLowerInvariant() switch
                    {
                        "none" => AttachedAccessoryMode.None,
                        "cell-changer" or "cellchanger" or "linear" => AttachedAccessoryMode.LinearCellChanger,
                        "autosampler" or "legacy-autosampler" => AttachedAccessoryMode.LegacyAutoSampler,
                        _ => throw new ArgumentException($"Unknown --accessory value '{next}'. Expected: none, cell-changer, autosampler."),
                    };
                    i++;
                    break;
                case "--autosampler-port" when next is not null:
                    result.AutoSamplerPort = int.Parse(next, System.Globalization.CultureInfo.InvariantCulture);
                    i++;
                    break;
                case "--ignore-scan-speed":
                    result.IgnoreScanSpeed = true;
                    break;
                case "--chianti-replay":
                    result.ChiantiReplay = true;
                    break;
                case "--pre-calibrated":
                    result.PreCalibrated = true;
                    break;
                case "--profile" when next is not null:
                    result.HardwareProfile = next.ToLowerInvariant() switch
                    {
                        "default" or "deterministic" => SimulatorHardwareProfile.DeterministicDefault,
                        "lambda35-0.4.5.18" or "lambda35" or "real" => SimulatorHardwareProfile.Lambda35Peak_0_4_5_18,
                        _ => throw new ArgumentException($"Unknown --profile value '{next}'. Expected: default, lambda35-0.4.5.18."),
                    };
                    i++;
                    break;
                case "--keep-passive-buffer-on-disconnect":
                    result.ClearPassiveBufferOnDisconnect = false;
                    break;
                case "--clear-passive-buffer-on-disconnect":
                    if (next is not null && !next.StartsWith('-'))
                    {
                        if (!bool.TryParse(next, out var clearOnDisconnect))
                        {
                            throw new ArgumentException($"Invalid --clear-passive-buffer-on-disconnect value '{next}'. Expected: true or false.");
                        }

                        result.ClearPassiveBufferOnDisconnect = clearOnDisconnect;
                        i++;
                    }
                    else
                    {
                        result.ClearPassiveBufferOnDisconnect = true;
                    }

                    break;
                case "--jitter" when next is not null:
                    result.JitterMode = Enum.Parse<SignalJitterMode>(next, ignoreCase: true);
                    i++;
                    break;
                case "--seed" when next is not null:
                    result.RandomSeed = int.Parse(next, System.Globalization.CultureInfo.InvariantCulture);
                    i++;
                    break;
                case "--fixtures-dir" when next is not null:
                    result.FixturesDirectory = next;
                    i++;
                    break;
                case "--spectrum-file":
                    if (string.IsNullOrWhiteSpace(next) || next.StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new ArgumentException("--spectrum-file requires a CSV file path.");
                    }

                    result.SpectrumFilePath = next;
                    i++;
                    break;
                case "--state-file" when next is not null:
                    result.StateFilePath = next;
                    i++;
                    break;
            }
        }

        if (result.ChiantiReplay)
        {
            if (!IPAddress.IsLoopback(result.BindAddress) || result.SpectrumFilePath is not null ||
                result.FixturesDirectory is not null || result.StateFilePath is not null ||
                result.AccessoryMode != AttachedAccessoryMode.None)
            {
                throw new ArgumentException("--chianti-replay requires loopback and its bundled fixture without state or accessory overrides.");
            }
            result.HardwareProfile = SimulatorHardwareProfile.Lambda35Peak_0_4_5_18;
            result.PreCalibrated = true;
            result.IgnoreScanSpeed = true;
            result.JitterMode = SignalJitterMode.None;
        }

        return result;
    }

    public static void PrintHelp()
    {
        Console.WriteLine(
            """
            FlowPilot.InstrumentSimulator.Cli - Virtual Phoenix UV/Vis instrument host

            Options:
              --bind <ip>                                 Bind address (default: 127.0.0.1)
              --port <port>                               Phoenix Mainboard TCP port (default: 7000)
              --accessory <mode>                          Mutually exclusive accessory: none | cell-changer | autosampler (default: none)
              --autosampler-port <port>                   Legacy AutoSampler TCP port when --accessory autosampler (default: 7001)
              --ignore-scan-speed                         Disable physical scan speed pacing
              --chianti-replay                            Use the fixed Chianti 1 fixture and replay simulator identity
              --pre-calibrated                            Start with power-on calibration marked complete
              --profile <name>                            Hardware behavior profile: default | lambda35-0.4.5.18 (default: default)
              --clear-passive-buffer-on-disconnect [bool] Clear passive scan buffer on TCP disconnect (default: true)
              --keep-passive-buffer-on-disconnect         Retain passive scan buffer across TCP disconnect (Branch B simulation)
              --jitter <mode>                             Signal jitter: None | Relative | Absolute (default: None)
              --seed <int>                                Random seed for deterministic jitter (default: 42)
              --fixtures-dir <dir>                        Directory of CSV spectra to register by filename
              --spectrum-file <path>                      CSV used as the default scan spectrum (otherwise flat 0.25 A)
              --state-file <path>                         Optional JSON snapshot file loaded on startup and saved on graceful shutdown
              -h, --help                                  Show this help message
            """);
    }
}
