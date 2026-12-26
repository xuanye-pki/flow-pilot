using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Tests.Host;

public sealed class StandaloneAcquisitionGuardTests
{
    private static readonly MpWavelengthScanParameters DefaultParams = new(
        StartWavelengthNm: 600.0,
        EndWavelengthNm: 400.0,
        IntervalNm: 1.0,
        ScanSpeedCode: 7,
        MeasurementMode: WavelengthScanMethodConstants.AbsorbanceMode,
        SlitBandwidthNm: 2.0,
        UvLampEnabled: true,
        VisibleLampEnabled: true,
        LampSwitchWavelengthNm: null);

    private static MethodSampleTemplateRow Row(string sampleId, string type = "Sample") =>
        new(Guid.NewGuid(), null, sampleId, type, null, null, null, "1", new Dictionary<Guid, string?>());

    [Fact]
    public void AllowsNullEmptyAndSingleNonControlSampleTemplate()
    {
        var compatibility = new ServiceCollection()
            .AddMethodsModule()
            .BuildServiceProvider()
            .GetRequiredService<IMethodAcquisitionCompatibility>();

        Assert.Empty(compatibility.EvaluateSampleTemplateCompatibility(null));
        Assert.Empty(compatibility.EvaluateSampleTemplateCompatibility(new([], [])));
        Assert.Empty(compatibility.EvaluateSampleTemplateCompatibility(
            new([Row("Single_1", "Sample")], [], ReplicatesPerSample: 1,
                FormatSettings: new(ControlAtStart: false, ControlEveryRows: null, ControlAtEnd: false))));
        Assert.Empty(compatibility.EvaluateSampleTemplateCompatibility(
            new([Row("Blank_1", "Blank")], [])));
    }

    [Theory]
    [MemberData(nameof(UnsupportedTemplates))]
    public async Task RejectsUnsupportedSampleTemplateOnMethodCheckAndStartAcquisitionWithoutDispatch(
        string caseName,
        MethodSampleTemplate template,
        string expectedField)
    {
        var revisionId = Guid.NewGuid();
        var configuration = new ScanMethodConfiguration(1, "Lambda 35 Peak", Acquisition: DefaultParams)
        {
            SampleTemplate = template,
        };
        var revision = new WavelengthScanMethodRevision(
            RevisionId: revisionId,
            MethodId: Guid.NewGuid(),
            MethodCode: "M-TEST-1",
            MethodName: $"Case {caseName}",
            MethodDescription: null,
            AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType,
            RevisionNumber: 1,
            DraftVersion: 1,
            Parameters: DefaultParams,
            EffectiveLampSwitchWavelengthNm: 340,
            ExpectedPointCount: 201,
            ScanSpeedNmPerMin: 240,
            ResultUnit: "A",
            SemanticDigest: "digest",
            PublishedAtUtc: DateTimeOffset.UtcNow,
            Publication: new ScanRevisionPublication(
                Configuration: configuration,
                ScanSpeedNmPerMin: 240,
                ResultUnit: "A",
                CapabilityVersion: "1",
                ValidationVersion: "1",
                ProcessingAlgorithmVersion: null,
                ResourceReferences: [],
                PublishedBy: null));

        var startCalls = 0;
        var acqService = StubProxy<IMeasurementAcquisitionService>.Create((method, args) => method.Name switch
        {
            nameof(IMeasurementAcquisitionService.GetAcquisitionByIdempotencyKeyAsync) =>
                Task.FromResult<AcquisitionRecord?>(null),
            nameof(IMeasurementAcquisitionService.StartAcquisitionAsync) =>
                HandleStart(ref startCalls),
            _ => throw new NotSupportedException(method.Name),
        });

        var methodQueries = StubProxy<IMethodQueries>.Create((method, args) => method.Name switch
        {
            nameof(IMethodQueries.GetRevisionAsync) => Task.FromResult<WavelengthScanMethodRevision?>(revision),
            nameof(IMethodQueries.IsMethodArchivedAsync) => Task.FromResult(false),
            _ => throw new NotSupportedException(method.Name),
        });

        var methodCapabilities = StubProxy<IMethodCapabilities>.Create((method, args) => method.Name switch
        {
            nameof(IMethodCapabilities.GetLambda35PeakCapabilities) => BuildCapabilities(),
            _ => throw new NotSupportedException(method.Name),
        });

        var methodValidation = StubProxy<IMethodValidation>.Create((method, args) => method.Name switch
        {
            nameof(IMethodValidation.ValidateDraft) => new MethodValidationResult(true, 201, 340, []),
            _ => throw new NotSupportedException(method.Name),
        });

        var registrationService = StubProxy<IInstrumentRegistrationService>.Create((method, args) => method.Name switch
        {
            nameof(IInstrumentRegistrationService.FindAsync) => Task.FromResult<RegisteredInstrument?>(new RegisteredInstrument(
                InstrumentId: "inst-phoenix-1",
                DisplayName: "Lambda 35 Peak Sim",
                Model: "Lambda 35 Peak",
                SerialNumber: "SN-TEST-001",
                Host: "127.0.0.1",
                Port: 5000,
                IsEnabled: true,
                VerifiedAtUtc: DateTime.UtcNow,
                ProtocolModel: "GA")),
            _ => throw new NotSupportedException(method.Name),
        });

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddMethodsModule();
        builder.Services.AddSingleton(acqService);
        builder.Services.AddSingleton(methodQueries);
        builder.Services.AddSingleton(methodCapabilities);
        builder.Services.AddSingleton(methodValidation);
        builder.Services.AddSingleton(registrationService);
        await using var app = builder.Build();
        app.MapAcquisitionApi();
        await app.StartAsync();

        try
        {
            using var client = app.GetTestClient();
            var check = await client.GetFromJsonAsync<JsonObject>($"/api/acquisitions/method-check?methodRevisionId={revisionId}");
            Assert.NotNull(check);
            Assert.False(check["isCompatible"]!.GetValue<bool>(), caseName);
            Assert.False(check["canStartAcquisition"]!.GetValue<bool>(), caseName);
            Assert.Contains(check["compatibilityIssues"]!.AsArray(), item =>
                item!["code"]!.GetValue<string>() == MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode &&
                item["field"]!.GetValue<string>() == expectedField);

            using var startResp = await client.PostAsJsonAsync("/api/acquisitions", new
            {
                idempotencyKey = $"guard-{caseName}",
                instrumentId = "inst-phoenix-1",
                methodRevisionId = revisionId,
                startWavelengthNm = 600.0,
                endWavelengthNm = 400.0,
                intervalNm = 1.0,
                scanSpeedCode = 7u,
            });
            Assert.Equal(HttpStatusCode.BadRequest, startResp.StatusCode);
            var err = await startResp.Content.ReadFromJsonAsync<JsonObject>();
            Assert.NotNull(err);
            Assert.Equal(MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode, err["code"]!.GetValue<string>());
            Assert.False(string.IsNullOrWhiteSpace(err["message"]!.GetValue<string>()));
            Assert.Equal(0, startCalls);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    public static TheoryData<string, MethodSampleTemplate, string> UnsupportedTemplates => new()
    {
        { "multiple-rows", new([Row("A"), Row("B")], []), "configuration.sampleTemplate.rows" },
        { "replicates-gt-1", new([Row("A")], [], ReplicatesPerSample: 2), "configuration.sampleTemplate.replicatesPerSample" },
        { "control-at-start", new([Row("A")], [], FormatSettings: new(ControlAtStart: true)), "configuration.sampleTemplate.formatSettings" },
        { "control-every-rows", new([Row("A")], [], FormatSettings: new(ControlEveryRows: 5)), "configuration.sampleTemplate.formatSettings" },
        { "control-at-end", new([Row("A")], [], FormatSettings: new(ControlAtEnd: true)), "configuration.sampleTemplate.formatSettings" },
        { "control-row", new([Row("Ctl_1", "Control")], []), "configuration.sampleTemplate.rows" },
    };

    private static Task<StartAcquisitionResult> HandleStart(ref int count)
    {
        count++;
        return Task.FromResult(new StartAcquisitionResult(StartAcquisitionStatus.InvalidParameters, null, "unexpected dispatch"));
    }

    private static Lambda35PeakCapabilities BuildCapabilities() => new(
        TargetModel: "Lambda 35 Peak",
        AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType,
        MinWavelengthNm: 190,
        MaxWavelengthNm: 1100,
        WavelengthMaxDecimals: 2,
        MinIntervalNm: 0.1,
        MaxIntervalNm: 10,
        IntervalMaxDecimals: 2,
        MaxExpectedPointCount: 10000,
        MinLampSwitchWavelengthNm: 290,
        MaxLampSwitchWavelengthNm: 370,
        DefaultLampSwitchWavelengthNm: 340,
        Speeds: [],
        Slits: [],
        MeasurementModes: []);

    public class StubProxy<T> : DispatchProxy where T : class
    {
        private Func<MethodInfo, object?[]?, object?> _handler = default!;

        public static T Create(Func<MethodInfo, object?[]?, object?> handler)
        {
            var proxy = Create<T, StubProxy<T>>();
            ((StubProxy<T>)(object)proxy)._handler = handler;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            _handler(targetMethod!, args);
    }
}
