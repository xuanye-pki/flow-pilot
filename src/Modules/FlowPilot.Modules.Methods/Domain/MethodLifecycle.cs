using FlowPilot.Modules.Methods.Contracts;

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

    public static (string Action, string ActorName, string Reason, string AuthMode, List<MethodValidationIssue> Issues)
        ValidateTransitionRequest(
            MethodLifecycleTransitionRequest? request,
            string? authenticatedActorName,
            MethodVerifiedPrincipal? principal)
    {
        var issues = new List<MethodValidationIssue>();
        if (request is null)
        {
            issues.Add(new("request", "MissingRequest", "必须提供生命周期操作请求。"));
            return (string.Empty, string.Empty, string.Empty, MethodLifecycleConstants.PreSecurityAuthMode, issues);
        }

        var action = request.Action?.Trim() ?? string.Empty;
        if (action is not (
            MethodLifecycleConstants.LockAction or
            MethodLifecycleConstants.UnlockAction or
            MethodLifecycleConstants.ReviewAction or
            MethodLifecycleConstants.ApproveAction))
        {
            issues.Add(new("action", "InvalidLifecycleAction", "操作必须为 lock、unlock、review 或 approve。"));
        }

        if (request.ExpectedMethodVersion <= 0)
        {
            issues.Add(new("expectedMethodVersion", "InvalidExpectedMethodVersion", "预期方法版本必须为正整数。"));
        }

        if (request.ExpectedDraftVersion <= 0)
        {
            issues.Add(new("expectedDraftVersion", "InvalidExpectedDraftVersion", "预期草稿版本必须为正整数。"));
        }

        if (request.RequestId is { } requestId && requestId == Guid.Empty)
        {
            issues.Add(new("requestId", "InvalidRequestId", "请求标识不能为全零 UUID。"));
        }

        var reason = request.Reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(reason))
        {
            issues.Add(new("reason", "MissingReason", "必须填写操作原因。"));
        }
        else if (reason.Length > MethodLifecycleConstants.MaxReasonLength || reason.Contains('\0'))
        {
            issues.Add(new("reason", "InvalidReason",
                $"操作原因长度不能超过 {MethodLifecycleConstants.MaxReasonLength} 个字符且不能包含 NUL 字符。"));
        }

        var authMode = principal is not null
            ? MethodLifecycleConstants.VerifiedAuthMode
            : MethodLifecycleConstants.PreSecurityAuthMode;
        var suppliedActor = request.ActorName?.Trim();
        string actorName;
        if (principal is not null)
        {
            actorName = string.IsNullOrWhiteSpace(authenticatedActorName)
                ? principal.Subject
                : authenticatedActorName.Trim();
            if (!string.IsNullOrWhiteSpace(suppliedActor) &&
                !string.Equals(suppliedActor, actorName, StringComparison.Ordinal))
            {
                issues.Add(new("actorName", "ActorIdentityMismatch", "请求中的操作人与当前已验证登录身份不一致。"));
            }
        }
        else
        {
            actorName = suppliedActor ?? string.Empty;
            if (string.IsNullOrWhiteSpace(actorName))
            {
                issues.Add(new("actorName", "MissingActorName", "未登录预安全模式下必须提供操作人姓名。"));
            }
        }

        if (actorName.Length > MethodLifecycleConstants.MaxActorNameLength ||
            actorName.Any(c => char.IsControl(c)))
        {
            issues.Add(new("actorName", "InvalidActorName",
                $"操作人姓名长度不能超过 {MethodLifecycleConstants.MaxActorNameLength} 个字符且不能包含控制字符。"));
        }

        return (action, actorName, reason, authMode, issues);
    }
}
