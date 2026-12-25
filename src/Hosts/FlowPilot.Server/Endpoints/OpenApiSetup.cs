using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.ScientificProcessing;
using System.Text.Json.Serialization.Metadata;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Server.DeviceHostAdapter;
using Microsoft.OpenApi;

namespace FlowPilot.Server.Endpoints;

public static class OpenApiSetup
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
    };

    public static IServiceCollection AddFlowPilotOpenApi(this IServiceCollection services)
    {
        services.ConfigureHttpJsonOptions(options =>
        {
            var json = options.SerializerOptions;
            json.AllowOutOfOrderMetadataProperties = true;
            var resolver = json.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver();
            json.TypeInfoResolver = resolver.WithAddedModifier(typeInfo =>
            {
                // Missing discriminator reaches the abstract base's object factory. Make it an HTTP 400,
                // rather than a NotSupportedException, without exposing an untyped configuration.
                if (typeInfo.Type == typeof(MethodConfiguration))
                    typeInfo.CreateObject = static () => throw new JsonException("Missing methodType discriminator.");
            });
        });
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "Flow Pilot Application API";
                document.Info.Version = "v1";
                document.Servers?.Clear();
                if (document.Paths is not null)
                {
                    foreach (var pathItem in document.Paths.Values)
                    {
                        if (pathItem.Operations is null) continue;
                        foreach (var operation in pathItem.Operations.Values)
                        {
                            if (string.Equals(operation.OperationId, "GetAcquisitionByIdempotencyKey", StringComparison.Ordinal) &&
                                operation.Parameters is not null)
                            {
                                foreach (var parameter in operation.Parameters)
                                {
                                    if (parameter is OpenApiParameter openApiParam &&
                                        string.Equals(openApiParam.Name, "idempotencyKey", StringComparison.Ordinal))
                                    {
                                        openApiParam.Required = true;
                                    }
                                }
                            }

                            if (operation.Responses is null) continue;
                            foreach (var response in operation.Responses.Values)
                            {
                                if (response.Content is not null &&
                                    response.Content.TryGetValue("application/octet-stream", out var mediaType))
                                {
                                    mediaType.Schema = new OpenApiSchema
                                    {
                                        Type = JsonSchemaType.String,
                                        Format = "binary",
                                    };
                                }
                            }
                        }
                    }
                }
                return Task.CompletedTask;
            });

            options.AddSchemaTransformer(async (schema, context, ct) =>
            {
                if (context.JsonTypeInfo.Type == typeof(MethodEquationPreviewEndpoints.EquationSpectrumPreviewRequest) &&
                    schema.Properties?.TryGetValue("yUnit", out var spectrumUnit) == true && spectrumUnit is OpenApiSchema ordinateUnit)
                {
                    ordinateUnit.Enum = MethodEquationPreviewEndpoints.SpectrumPreviewUnits
                        .Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
                }

                if (context.JsonTypeInfo.Type == typeof(MethodValidationIssue) &&
                    schema.Properties?.TryGetValue("severity", out var issueSeverity) == true &&
                    issueSeverity is OpenApiSchema severity)
                {
                    severity.Type = JsonSchemaType.String;
                    (schema.Required ??= new HashSet<string>(StringComparer.Ordinal)).Add("severity");
                }

                if (typeof(MethodConfiguration).IsAssignableFrom(context.JsonTypeInfo.Type) &&
                    schema.Properties?.ContainsKey("methodType") == true)
                {
                    (schema.Required ??= new HashSet<string>(StringComparer.Ordinal)).Add("methodType");
                }

                if (context.JsonTypeInfo.Type == typeof(MethodSampleTemplateRow) &&
                    schema.Properties?.TryGetValue("values", out var sampleValues) == true &&
                    sampleValues is OpenApiSchema { AdditionalProperties: OpenApiSchema valueSchema })
                {
                    // ASP.NET does not infer nullable element values inside this dictionary.
                    valueSchema.Type = JsonSchemaType.String | JsonSchemaType.Null;
                }

                if (context.JsonTypeInfo.Type == typeof(WorkflowNode) && schema.Properties is { } properties)
                {
                    var formula = await context.GetOrCreateSchemaAsync(typeof(WorkflowFormula), null, ct);
                    properties["config"] = new OpenApiSchema
                    {
                        AnyOf = [formula, new OpenApiSchema { Type = JsonSchemaType.Object }],
                    };
                }

                if (context.JsonTypeInfo.Type is var dto && schema.Properties is { } traceFields &&
                    (dto == typeof(WorkflowFormulaTrace) || dto == typeof(WorkflowExecutionFormulaTrace) ||
                     dto == typeof(FormulaTraceSpectrum) || dto == typeof(FormulaTraceSampleField) ||
                     dto == typeof(FormulaTraceEquation) || dto == typeof(FormulaTraceVersion) ||
                     dto == typeof(FormulaTraceFunction) || dto == typeof(FormulaTraceActualInput)))
                {
                    schema.AdditionalPropertiesAllowed = false;
                    schema.Required = traceFields.Keys.Where(name => name is not "actualInputs" and not "executedVersions")
                        .ToHashSet(StringComparer.Ordinal);
                    foreach (var name in new[] { "actualInputs", "executedVersions" })
                        if (traceFields.TryGetValue(name, out var field) && field is OpenApiSchema { Type: { } fieldType } optional)
                            optional.Type = fieldType & ~JsonSchemaType.Null;
                }

                if (schema.Type is { } type &&
                    type.HasFlag(JsonSchemaType.String) &&
                    (type.HasFlag(JsonSchemaType.Integer) || type.HasFlag(JsonSchemaType.Number)))
                {
                    schema.Type = type & ~JsonSchemaType.String;
                    schema.Pattern = null;
                }

            });
        });

        return services;
    }

    public static WebApplication BuildOpenApiDocumentApp(Action<IWebHostBuilder>? configureWebHost = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
            ApplicationName = typeof(OpenApiSetup).Assembly.GetName().Name,
        });
        builder.Logging.ClearProviders();
        configureWebHost?.Invoke(builder.WebHost);
        builder.Services.AddSingleton<RuntimeGateState>();
        builder.Services.AddScientificProcessingModule();
        builder.Services.AddServerDeviceHostAdapter();
        builder.Services.AddFlowPilotOpenApi();

        var app = builder.Build();
        app.MapOpenApi();
        app.MapAcquisitionApi();
        app.MapInstrumentApi();
        app.MapWorkflowApi();
        app.MapMethodApi();
        app.MapSamplesApi();
        app.MapWorkflowRunApi();
        app.MapScientificCalculationApi();
        return app;
    }

    public static async Task<string> GenerateOpenApiJsonAsync(CancellationToken cancellationToken = default)
    {
        await using var app = BuildOpenApiDocumentApp(webHost =>
            webHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0)));
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var baseAddress = app.Urls.FirstOrDefault()
                ?? throw new InvalidOperationException("OpenAPI export host did not bind to an address.");
            using var client = new HttpClient { BaseAddress = new Uri(baseAddress) };
            using var response = await client.GetAsync("/openapi/v1.json", cancellationToken).ConfigureAwait(false);
            var rawJson = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"OpenAPI endpoint returned {(int)response.StatusCode}: {rawJson}");
            }
            return FormatOpenApiJson(rawJson);
        }
        finally
        {
            await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    public static string FormatOpenApiJson(string rawJson)
    {
        using var document = JsonDocument.Parse(rawJson);
        return JsonSerializer.Serialize(document.RootElement, IndentedJsonOptions).Replace("\r\n", "\n") + "\n";
    }
}
