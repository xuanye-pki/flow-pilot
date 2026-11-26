namespace FlowPilot.Modules.ScientificData.Contracts.SpFormat;

public sealed class SpFormatException : FormatException
{
    public SpFormatException()
    {
    }

    public SpFormatException(string message)
        : base(message)
    {
    }

    public SpFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class SpIntegrityException : FormatException
{
    public SpIntegrityException()
    {
    }

    public SpIntegrityException(string message)
        : base(message)
    {
    }

    public SpIntegrityException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
