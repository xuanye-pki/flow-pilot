namespace FlowPilot.Tests.Host;

internal static class WorkflowFormulaFixtures
{
    public const string Number = """
        {"numericVariables":[],"steps":[{"name":"Reading","expression":"1","registerResult":true}]}
        """;

    public const string Colour = """
        {"numericVariables":[],"steps":[
          {"name":"A420","expression":"YVal(420)","registerResult":false},
          {"name":"A520","expression":"YVal([Spectrum], 520)","registerResult":false},
          {"name":"A620","expression":"YVal(620)","registerResult":false},
          {"name":"Factor","expression":"10 / 2","registerResult":false},
          {"name":"ColourIntensity","expression":"0 + [A420]*[Factor] + [A520]*[Factor] + [A620]*[Factor]","unit":"Abs","registerResult":true}
        ]}
        """;

    public const string Hue = """
        {"numericVariables":[],"steps":[
          {"name":"A420","expression":"YVal(420)","registerResult":false},
          {"name":"A520","expression":"YVal(520)","registerResult":false},
          {"name":"Hue","expression":"[A420] / [A520]","registerResult":true}
        ]}
        """;

    public const string PercentTransmittance = """
        {"numericVariables":[],"steps":[
          {"name":"T420_1","expression":"YVal(420.1)","unit":"%T","registerResult":true}
        ]}
        """;
}
