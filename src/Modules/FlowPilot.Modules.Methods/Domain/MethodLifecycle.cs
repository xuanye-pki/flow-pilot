namespace FlowPilot.Modules.Methods.Domain;

internal sealed record MethodLifecycle(string Status, int Version)
{
    public static MethodLifecycle Initial { get; } = new("draft", 1);

    public bool IsReadOnly => Version < 1 || Status is not ("draft" or "unlocked");

    public MethodLifecycle? Transition(string action)
    {
        if (Version < 1)
        {
            return null;
        }

        return (Status, action) switch
        {
            ("draft" or "unlocked", "lock") => new MethodLifecycle("locked", Version),
            ("locked", "review") => new MethodLifecycle("reviewed", Version),
            ("locked" or "reviewed", "approve") => new MethodLifecycle("approved", Version),
            ("locked" or "reviewed" or "approved", "unlock") when Version < int.MaxValue =>
                new MethodLifecycle("unlocked", Version + 1),
            _ => null,
        };
    }
}
