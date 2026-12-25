using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Ports;

internal interface IMethodReceiptRepository
{
    Task<MethodCreateReceiptRecord?> ReadCreateReceiptAsync(
        Guid requestId,
        MethodVerifiedPrincipal? principal,
        CancellationToken ct = default);

    Task<bool> HasConflictingCreateReceiptAsync(
        Guid requestId,
        bool isLegacy,
        CancellationToken ct = default);

    Task InsertCreateReceiptAsync(
        Guid requestId,
        string requestJson,
        string responseJson,
        MethodVerifiedPrincipal? principal,
        byte[]? digest,
        CancellationToken ct = default);

    Task<MethodPublishReceiptRecord?> ReadPublishReceiptAsync(
        Guid requestId,
        string actorKey,
        MethodVerifiedPrincipal? principal,
        CancellationToken ct = default);

    Task<bool> HasConflictingPublishReceiptAsync(
        Guid requestId,
        bool isLegacy,
        string anonymousActorKey,
        CancellationToken ct = default);

    Task InsertPublishReceiptAsync(
        string actorKey,
        Guid requestId,
        long? expectedLibraryVersion,
        Guid methodId,
        long draftVersion,
        Guid revisionId,
        MethodVerifiedPrincipal? principal,
        byte[]? digest,
        CancellationToken ct = default);

    Task<MethodLifecycleEventRecord?> ReadLifecycleEventByRequestIdAsync(
        Guid requestId,
        CancellationToken ct = default);
}
