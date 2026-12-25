using System.Text.Json;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application.Drafts;

internal sealed class CreateMethodHandler(
    IMethodsUnitOfWork unitOfWork,
    IMethodInstrumentCatalog instrumentCatalog)
{
    public async Task<CreateWavelengthScanMethodResult> HandleAsync(
        CreateMethodDraftRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodVerifiedPrincipal? principal = null,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false,
        int preparedCopyVersion = 0,
        bool manualDormantCopy = false)
    {
        if (request.Configuration is { SampleTemplate: { } template } &&
            MethodSamplePreparationRules.ClientIssue(template, preparationSupport) is { } unsupported)
            return new(Issues: [unsupported]);
        if (request.RequestId == Guid.Empty)
            return new(Issues: [new("requestId", "InvalidRequestId", "必须提供有效的保存请求标识。")]);

        // Preserve catalog-based model/tier rejection before receipt/validation checks (previously in MethodEndpoints).
        if (MethodWireAndValidationRules.ValidateCatalogInstrumentTier(
                request.Configuration, request.InstrumentTier, instrumentCatalog.GetProducts()) is { } catalogTierIssue)
            return new(Issues: [catalogTierIssue]);

        var name = request.Name?.Trim() ?? string.Empty;
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var (configuration, precisionIssue) = MethodWireAndValidationRules.ReadDecimalWire(
            request.Configuration,
            request.WavelengthDecimalText,
            request.TimeDriveDecimalText,
            request.ScanningQuantDecimalText,
            request.ThermalDecimalText,
            request.SipperDecimalText,
            request.AutoSamplerDecimalText,
            request.PeltierDecimalText);
        if (precisionIssue is not null)
            return new(Issues: [precisionIssue]);
        if (!allowPeakThresholdPair && configuration is { } submitted && MethodPeakThresholdPair.HasAny(submitted.Processing))
            return new(Issues: [MethodWireAndValidationRules.PeakThresholdPairClientIssue]);

        var (copyOptions, copyError) = MethodCopyRules.ValidateCopyRequestOptions(
            request, configuration, preparedCopyVersion, manualDormantCopy);
        if (copyError is not null)
            return copyError;

        var origin = request.Origin;
        var newFolder = request.NewFolder is { } proposed ? proposed with { Name = proposed.Name?.Trim() } : null;

        // Legacy first-save receipt comparison requires the original JSON shape when no C5 options were supplied.
        object requestContent = principal is not null
            ? new { Name = name, Description = description, Configuration = configuration, request.FolderId, Origin = origin, NewFolder = newFolder }
            : origin is null && newFolder is null
            ? new { Name = name, Description = description, Configuration = configuration, request.FolderId, Actor = (string?)null }
            : new { Name = name, Description = description, Configuration = configuration, request.FolderId, Actor = (string?)null, Origin = origin, NewFolder = newFolder };
        if (request.PreparedCalibrationEdits is { } explicitEdits)
            requestContent = new { Draft = requestContent, PreparedCalibrationEdits = explicitEdits };
        if (request.PreparedQuantEdits is { } quantEdits)
            requestContent = new { Draft = requestContent, PreparedQuantEdits = quantEdits };
        if (request.PreparedCalibrationModelEdits is { } modelEdits)
            requestContent = new { Draft = requestContent, PreparedCalibrationModelEdits = modelEdits };
        if (request.PreparedWorkingCopySettingsEdits is { } settingsEdits)
            requestContent = new { Draft = requestContent, PreparedWorkingCopySettingsEdits = settingsEdits };
        if (request.PreparedCalibrationAppends is { } calibrationAppends)
            requestContent = new { Draft = requestContent, PreparedCalibrationAppends = calibrationAppends };
        // Later opt-ins must not match an older receipt with one intent removed.
        if (preparedCopyVersion is 4 or 5 or 6)
            requestContent = new { Draft = requestContent, PreparedSaveAsVersion = preparedCopyVersion };
        if (manualDormantCopy)
            requestContent = new { Draft = requestContent, ManualDormantCopyVersion = 1 };
        if (copyOptions!.AllowSampleTextEdits)
            requestContent = new { Draft = requestContent, PreparedSampleTextEditsVersion = 1 };
        if (copyOptions.AllowSampleDisplayEdits)
            requestContent = new { Draft = requestContent, PreparedSampleDisplayEditsVersion = 1 };
        if (copyOptions.AllowWaveDormantBaselineEdits)
            requestContent = new { Draft = requestContent, PreparedWaveDormantBaselineEditsVersion = 1 };
        if (copyOptions.AllowWaveDormantAnalyticalEdits)
            requestContent = new { Draft = requestContent, PreparedWaveDormantAnalyticalEditsVersion = 1 };

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);

        // Serialize concurrent first saves for this key, including the comparison of the original input.
        await tx.AcquireAdvisoryLockAsync($"methods.create:{request.RequestId:D}", ct).ConfigureAwait(false);

        var replay = await tx.Receipts.ReadCreateReceiptAsync(request.RequestId, principal, ct).ConfigureAwait(false);
        var candidate = principal is not null || replay is not null
            ? JsonSerializer.SerializeToElement(requestContent, MethodCommandDigest.ReceiptComparisonOptions)
            : default;
        var requestDigest = principal is null ? null : MethodCommandDigest.Compute(candidate);
        if (replay is not null)
        {
            // Compare without casting unvalidated payload to JSONB, including legacy pre-upgrade receipts.
            if (requestDigest is not null && !requestDigest.AsSpan().SequenceEqual(replay.Digest) ||
                !JsonElement.DeepEquals(MethodCommandDigest.Deserialize<JsonElement>(replay.RequestJson), candidate))
                return new(RequestConflict: true);

            var original = MethodCommandDigest.Deserialize<WavelengthScanMethodDetail>(replay.ResponseJson);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new(Method: MethodWireAndValidationRules.ProjectDecimalWire(original));
        }

        // Never take an old receipt as evidence for a guessed issuer, or repeat a verified
        // operation in the legacy lane after authentication was lost.
        if (await tx.Receipts.HasConflictingCreateReceiptAsync(request.RequestId, isLegacy: principal is null, ct).ConfigureAwait(false))
            return new(RequestConflict: true);

        if (MethodWireAndValidationRules.ValidateSupportedInstrumentTier(request.InstrumentTier) is { } tierIssue)
            return new(Issues: [tierIssue]);
        var validation = MethodConfigurationRules.Validate(name, description, configuration, draftOnly: true);
        if (!validation.IsValid)
            return new(Issues: validation.Issues);

        // Legacy producers may omit exact numeric companions on ordinary saves. This
        // protected copy operations require all of the same typed optical values to be proven.
        var preparedCopyPrecision = configuration switch
        {
            ScanningQuantMethodConfiguration => request.ScanningQuantDecimalText is not null,
            WavelengthQuantMethodConfiguration discrete => request.WavelengthDecimalText?.Count == discrete.Wavelengths.Count,
            _ => false,
        };

        if (newFolder is not null && request.FolderId is not null)
            return new(Issues: [new("folderId", "AmbiguousMethodDestination", "请选择现有文件夹或新建文件夹，不能同时指定。")]);
        if (newFolder is not null && !MethodFolderRules.IsValidFolderName(newFolder.Name))
            return new(Issues: [new("newFolder.name", "InvalidFolderName", "新建文件夹名称无效。")]);

        // Match the folder command's lock order, including deletion/reassignment: assignment
        // takes a shared hierarchy lock before a destination or source row; staging needs an
        // exclusive hierarchy writer lock because it also inserts a folder.
        if (newFolder is not null)
            await tx.Folders.LockHierarchyExclusiveAsync(ct).ConfigureAwait(false);
        else if (request.FolderId is not null)
            await tx.Folders.LockAssignmentsSharedAsync(ct).ConfigureAwait(false);

        var parent = newFolder is null ? request.FolderId : newFolder.ParentFolderId;
        if (parent is { } destination && !await tx.Folders.ExistsForKeyShareAsync(destination, ct).ConfigureAwait(false))
            return new(Issues: [new("folderId", "DestinationFolderNotFound", "目标文件夹不存在。")]);

        if (origin is not null)
        {
            if (origin.Operation is not ("Clone" or "SaveAs") || origin.SourceMethodId == Guid.Empty || origin.SourceDraftVersion <= 0)
                return new(Issues: [new("origin", "InvalidMethodOrigin", "复制来源或来源草稿版本无效。")]);

            var sourceHead = await tx.Methods.LockForShareAndGetHeadAsync(origin.SourceMethodId, ct).ConfigureAwait(false);
            var originOutcome = MethodCopyRules.ResolveOriginCopyConfiguration(
                origin,
                sourceHead?.ToOriginSnapshot(),
                configuration,
                preparationSupport,
                allowPeakThresholdPair,
                preparedCopyVersion,
                preparedCopyPrecision,
                request.PreparedCalibrationEdits,
                request.PreparedQuantEdits,
                request.PreparedCalibrationModelEdits,
                request.PreparedWorkingCopySettingsEdits,
                request.PreparedCalibrationAppends,
                manualDormantCopy,
                copyOptions.AllowSampleTextEdits,
                copyOptions.AllowSampleDisplayEdits,
                copyOptions.AllowWaveDormantBaselineEdits,
                copyOptions.AllowWaveDormantAnalyticalEdits);
            if (originOutcome.Error is { } originError)
                return originError;
            if (originOutcome.ExactSource is { } exactSource)
                configuration = exactSource;
        }

        Guid? targetFolderId = request.FolderId;
        if (newFolder is not null)
        {
            var createdFolderId = Guid.NewGuid();
            var folderOutcome = await tx.Folders
                .InsertAsync(createdFolderId, newFolder.ParentFolderId, newFolder.Name!, ct)
                .ConfigureAwait(false);
            if (folderOutcome.NameConflict)
                return new(Conflict: new("MethodDestinationFolderConflict", "此目录下已有同名文件夹。请选择现有目录或更改新目录名称。"));
            targetFolderId = createdFolderId;
        }

        var id = Guid.NewGuid();
        var timestamp = await tx.Methods.GetCurrentUtcTimestampAsync(ct).ConfigureAwait(false);
        var timestampOffset = new DateTimeOffset(DateTime.SpecifyKind(timestamp, DateTimeKind.Utc));
        var draftJson = JsonSerializer.Serialize(configuration, MethodCommandDigest.JsonOptions);
        var acquisitionType = MethodConfigurationRules.IsExecutableScan(configuration)
            ? WavelengthScanMethodConstants.MpAcquisitionType
            : null;
        var head = new MethodHeadState(
            MethodId: id,
            MethodCode: id.ToString(),
            Name: name,
            Description: description,
            AcquisitionType: acquisitionType,
            MethodType: configuration.Type,
            DraftVersion: 1,
            LibraryVersion: 1,
            LifecycleStatus: MethodLifecycle.Initial.Status,
            MethodVersion: MethodLifecycle.Initial.Version,
            HasDraft: true,
            Configuration: configuration,
            DraftConfigurationJson: draftJson,
            LatestPublishedRevisionId: null,
            LatestPublishedRevisionNumber: null,
            LatestPublishedDraftVersion: null,
            LatestPublishedAtUtc: null,
            CreatedAtUtc: timestampOffset,
            UpdatedAtUtc: timestampOffset,
            FolderId: targetFolderId,
            UpdatedBy: updatedBy,
            Origin: origin,
            ArchivedAtUtc: null);

        var originalResponse = head.ToDetail([], projectDecimalText: false);
        var created = await tx.Methods.TryInsertMethodAsync(
            new InsertMethodRecord(
                MethodId: head.MethodId,
                InstrumentModel: configuration.InstrumentModel,
                AcquisitionType: head.AcquisitionType,
                MethodType: head.MethodType,
                Name: head.Name,
                Description: head.Description,
                CreatedAtUtc: timestamp,
                UpdatedAtUtc: timestamp,
                FolderId: head.FolderId,
                UpdatedBy: head.UpdatedBy,
                CopiedFromMethodId: origin?.SourceMethodId,
                CopiedFromDraftVersion: origin?.SourceDraftVersion,
                CopyOperation: origin?.Operation),
            ct).ConfigureAwait(false);

        if (!created)
            return new(Conflict: new("MethodNameConflict", "目录中已有同名方法。"));

        await tx.Receipts.InsertCreateReceiptAsync(
            request.RequestId,
            JsonSerializer.Serialize(requestContent, MethodCommandDigest.JsonOptions),
            JsonSerializer.Serialize(originalResponse, MethodCommandDigest.JsonOptions),
            principal,
            requestDigest,
            ct).ConfigureAwait(false);

        await tx.Methods.UpsertDraftAsync(
            new UpsertMethodDraftRecord(
                head.MethodId,
                head.DraftVersion,
                head.UpdatedAtUtc,
                head.UpdatedBy,
                JsonSerializer.Serialize(MethodWireAndValidationRules.WithProcessing(configuration), MethodCommandDigest.JsonOptions)),
            ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(Method: MethodWireAndValidationRules.ProjectDecimalWire(originalResponse));
    }
}
