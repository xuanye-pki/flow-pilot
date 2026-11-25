using FlowPilot.Modules.Workflow;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.Reporting;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHealthChecks();
builder.Services.AddWorkflowModule();
builder.Services.AddSamplesModule();
builder.Services.AddMethodsModule();
builder.Services.AddMeasurementModule();
builder.Services.AddInstrumentsModule();
builder.Services.AddScientificProcessingModule();
builder.Services.AddScientificDataModule();
builder.Services.AddReportingModule();

var app = builder.Build();
app.MapHealthChecks("/health/live");
app.Run();

public partial class Program;
