using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.S0Probe.Runner.Windows;

public sealed record W5IntegrityConflictDetail(
    uint PointIndex,
    float ExistingWavelengthNm,
    float IncomingWavelengthNm,
    int ExistingSampleAdc,
    int IncomingSampleAdc,
    int ExistingReferenceAdc,
    int IncomingReferenceAdc,
    IReadOnlyList<string> ConflictingFields,
    bool OriginalValuePreserved);

public sealed record W5IdempotencyAndErrorsMetrics(
    float StartWavelengthNm,
    float EndWavelengthNm,
    float IntervalNm,
    PhoenixScanSpeed? ConfiguredScanSpeed,
    int ExpectedPointCount,
    int ObservedPointCount,
    int ChunkCount,
    bool IsContiguousFromZero,
    uint RepeatReadStartIndex,
    PhoenixResponseType? RepeatReadResponse,
    int RepeatReadReturnedPointCount,
    int IdempotentDuplicatePointsDeduplicated,
    bool IntegrityConflictDetected,
    bool AcquisitionIsolated,
    W5IntegrityConflictDetail? IntegrityConflict,
    uint? RewindCursorBefore,
    uint? RewindRequestedIndex,
    PhoenixResponseType? RewindReadResponse,
    uint? SkipAheadRequestedIndex,
    PhoenixResponseType? SkipAheadResponse,
    int? SkipAheadReturnedPointCount,
    PhoenixResponseType? UnauthenticatedScanResponse,
    PhoenixResponseType? BusyScanResponse,
    PhoenixSystemState? PostScanState,
    bool LogoutSucceeded);
