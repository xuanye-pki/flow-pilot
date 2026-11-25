namespace FlowPilot.Integrations.PhoenixProtocol;

public sealed record PhoenixCommandPayload(
    PhoenixCommandId Id,
    ReadOnlyMemory<byte> Arguments)
{
    public static PhoenixCommandPayload Empty(PhoenixCommandId id) => new(id, ReadOnlyMemory<byte>.Empty);
}

public sealed record PhoenixFrame
{
    public required PhoenixMessageType MessageType { get; init; }
    public PhoenixAckCode AckCode { get; init; } = PhoenixAckCode.Ok;
    public required PhoenixDeviceType Source { get; init; }
    public required PhoenixDeviceType Destination { get; init; }
    public required ushort SequenceNumber { get; init; }
    public PhoenixCommandPayload? Command { get; init; }
    public int RawLength { get; init; }

    public static PhoenixFrame CreateData(
        PhoenixDeviceType source,
        PhoenixDeviceType destination,
        ushort sequenceNumber,
        PhoenixCommandId commandId,
        ReadOnlyMemory<byte> arguments = default)
        => new()
        {
            MessageType = PhoenixMessageType.Data,
            Source = source,
            Destination = destination,
            SequenceNumber = sequenceNumber,
            Command = new PhoenixCommandPayload(commandId, arguments),
        };

    public static PhoenixFrame CreateResponse(
        PhoenixDeviceType source,
        PhoenixDeviceType destination,
        ushort sequenceNumber,
        PhoenixCommandId commandId,
        PhoenixResponseType responseType,
        ReadOnlySpan<byte> responseData = default)
    {
        var args = new byte[1 + responseData.Length];
        args[0] = (byte)responseType;
        if (!responseData.IsEmpty)
        {
            responseData.CopyTo(args.AsSpan(1));
        }

        return CreateData(source, destination, sequenceNumber, commandId, args);
    }

    public static PhoenixFrame CreateAck(
        PhoenixDeviceType source,
        PhoenixDeviceType destination,
        ushort sequenceNumber,
        PhoenixAckCode ackCode = PhoenixAckCode.Ok)
        => new()
        {
            MessageType = PhoenixMessageType.Ack,
            AckCode = ackCode,
            Source = source,
            Destination = destination,
            SequenceNumber = sequenceNumber,
        };

    public static PhoenixFrame CreateNack(
        PhoenixDeviceType source,
        PhoenixDeviceType destination,
        ushort sequenceNumber,
        PhoenixAckCode ackCode = PhoenixAckCode.DestUnreachable)
        => new()
        {
            MessageType = PhoenixMessageType.Nack,
            AckCode = ackCode,
            Source = source,
            Destination = destination,
            SequenceNumber = sequenceNumber,
        };
}
