using System.Globalization;

namespace Scada.Protocol.Iec104;

/// <summary>
/// Optional test/debug trace of one IEC 104 I/S frame. It is emitted only when a trace sink is explicitly
/// supplied to <see cref="Iec104EndpointClient"/>; production instances never enable it.
/// </summary>
internal sealed record Iec104SequenceTraceEntry(
    DateTimeOffset Timestamp,
    string ConnectionId,
    string Direction,
    string FrameType,
    int SendSequenceNumber,
    int ReceiveSequenceNumber,
    int LastConfirmedReceiveSequenceNumber,
    int UnconfirmedIFrames,
    bool SFrameSent,
    string SFrameReason)
{
    public string ToTraceLine()
        => string.Create(
            CultureInfo.InvariantCulture,
            $"timestamp={Timestamp:O} connection_id={ConnectionId} direction={Direction} frame_type={FrameType} " +
            $"send_sequence_number={SendSequenceNumber} receive_sequence_number={ReceiveSequenceNumber} " +
            $"last_confirmed_receive_sequence_number={LastConfirmedReceiveSequenceNumber} " +
            $"unconfirmed_i_frames={UnconfirmedIFrames} s_frame_sent={SFrameSent} s_frame_reason={SFrameReason}");
}
