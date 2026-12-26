namespace FlowPilot.Modules.Methods.Contracts;

public sealed class MethodNameConflictException : Exception
{
    public const string DefaultMessage = "目录中已有同名方法。";

    public MethodNameConflictException()
        : base(DefaultMessage)
    {
    }

    public MethodNameConflictException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
