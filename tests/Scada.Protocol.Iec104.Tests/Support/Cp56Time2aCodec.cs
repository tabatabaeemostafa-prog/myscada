namespace Scada.Protocol.Iec104.Tests.Support;

/// <summary>
/// Independent CP56Time2a (7-octet) encoder/decoder used as the oracle for mapper tests.
/// Layout: [ms(lo)][ms(hi)][min|IV][hour|SU][day|DOW][month][year] (all little-endian; year = 0..99).
/// </summary>
internal static class Cp56Time2aCodec
{
    public static byte[] Encode(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        int msecOfMinute = (utc.Second * 1000) + utc.Millisecond;
        int dayOfWeek = utc.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)utc.DayOfWeek; // IEC: 1=Monday .. 7=Sunday

        return
        [
            (byte)(msecOfMinute & 0xFF),
            (byte)((msecOfMinute >> 8) & 0xFF),
            (byte)(utc.Minute & 0x3F),
            (byte)(utc.Hour & 0x1F),
            (byte)(((dayOfWeek & 0x07) << 5) | (utc.Day & 0x1F)),
            (byte)(utc.Month & 0x0F),
            (byte)(utc.Year % 100),
        ];
    }

    public static (DateTime Utc, bool Invalid, bool Substituted, bool SummerTime) Decode(byte[] encoded)
    {
        if (encoded.Length < 7)
            throw new ArgumentException("CP56Time2a needs 7 octets.", nameof(encoded));

        int msecOfMinute = encoded[0] | (encoded[1] << 8);
        int millisecond = msecOfMinute % 1000;
        int second = msecOfMinute / 1000;
        bool invalid = (encoded[2] & 0x80) != 0;
        bool substituted = (encoded[2] & 0x40) != 0;
        int minute = encoded[2] & 0x3F;
        bool summerTime = (encoded[3] & 0x80) != 0;
        int hour = encoded[3] & 0x1F;
        int day = encoded[4] & 0x1F;
        int month = encoded[5] & 0x0F;
        int year = 2000 + (encoded[6] & 0x7F);

        var utc = new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Utc);
        return (utc, invalid, substituted, summerTime);
    }
}
