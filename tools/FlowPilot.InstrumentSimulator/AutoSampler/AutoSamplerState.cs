using System.Text.Json;

namespace FlowPilot.InstrumentSimulator.AutoSampler;

public sealed class AutoSamplerState
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Lock _lock = new();

    private int _x;
    private int _y;
    private int _z;
    private int _pumpMode;
    private string _pumpDirection = "DOWN";
    private bool _pumpEnabled;
    private bool _pumpRunning;

    public (int X, int Y, int Z) GetPosition()
    {
        lock (_lock)
        {
            return (_x, _y, _z);
        }
    }

    public void SetX(int x)
    {
        lock (_lock)
        {
            _x = x;
        }
    }

    public void SetY(int y)
    {
        lock (_lock)
        {
            _y = y;
        }
    }

    public void SetZ(int z)
    {
        lock (_lock)
        {
            _z = z;
        }
    }

    public void SetXY(int x, int y)
    {
        lock (_lock)
        {
            _x = x;
            _y = y;
        }
    }

    public int GetPumpMode()
    {
        lock (_lock)
        {
            return _pumpMode;
        }
    }

    public void SetPumpMode(int mode)
    {
        lock (_lock)
        {
            _pumpMode = mode;
        }
    }

    public string GetPumpDirection()
    {
        lock (_lock)
        {
            return _pumpDirection;
        }
    }

    public void SetPumpDirection(string direction)
    {
        lock (_lock)
        {
            _pumpDirection = direction;
        }
    }

    public bool IsPumpEnabled()
    {
        lock (_lock)
        {
            return _pumpEnabled;
        }
    }

    public void SetPumpEnabled(bool enabled)
    {
        lock (_lock)
        {
            _pumpEnabled = enabled;
        }
    }

    public bool IsPumpRunning()
    {
        lock (_lock)
        {
            return _pumpRunning;
        }
    }

    public void SetPumpRunning(bool running)
    {
        lock (_lock)
        {
            _pumpRunning = running;
        }
    }

    public void SaveSnapshot(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        AutoSamplerSnapshot snapshot;
        lock (_lock)
        {
            snapshot = new AutoSamplerSnapshot
            {
                XPosition = _x,
                YPosition = _y,
                ZPosition = _z,
                PumpMode = _pumpMode,
                PumpDirection = _pumpDirection,
                PumpEnabled = _pumpEnabled,
                PumpRunning = _pumpRunning,
            };
        }

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(filePath, JsonSerializer.Serialize(snapshot, _jsonOptions));
    }

    public bool LoadSnapshotIfExists(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            return false;
        }

        var snapshot = JsonSerializer.Deserialize<AutoSamplerSnapshot>(File.ReadAllText(filePath), _jsonOptions);
        if (snapshot is null)
        {
            return false;
        }

        lock (_lock)
        {
            _x = snapshot.XPosition;
            _y = snapshot.YPosition;
            _z = snapshot.ZPosition;
            _pumpMode = snapshot.PumpMode;
            _pumpDirection = string.IsNullOrWhiteSpace(snapshot.PumpDirection) ? "DOWN" : snapshot.PumpDirection;
            _pumpEnabled = snapshot.PumpEnabled;
            _pumpRunning = snapshot.PumpRunning;
        }

        return true;
    }

    private sealed class AutoSamplerSnapshot
    {
        public int XPosition { get; set; }
        public int YPosition { get; set; }
        public int ZPosition { get; set; }
        public int PumpMode { get; set; }
        public string PumpDirection { get; set; } = "DOWN";
        public bool PumpEnabled { get; set; }
        public bool PumpRunning { get; set; }
    }
}
