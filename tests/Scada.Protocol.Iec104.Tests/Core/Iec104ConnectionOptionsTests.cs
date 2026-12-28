using Scada.Core;
using Xunit;

namespace Scada.Protocol.Iec104.Tests.Core;

public class Iec104ConnectionOptionsTests
{
    [Fact]
    public void Defaults_MatchThePhase0Contract_AndValidate()
    {
        var options = new Iec104ConnectionOptions();

        Assert.Equal("127.0.0.1", options.Host);
        Assert.Equal(2404, options.Port);
        Assert.Equal(PointCatalog.Digital, options.Point);
        Assert.Equal(TimeSpan.FromSeconds(3), options.ConnectTimeout);
        Assert.Equal(TimeSpan.FromSeconds(3), options.StartDtTimeout);
        Assert.Equal(TimeSpan.FromSeconds(3), options.GiTimeout);
        Assert.Equal(TimeSpan.FromSeconds(20), options.T3KeepAlive);
        Assert.Equal(3, options.MaxRetries);
        Assert.Equal(TimeSpan.FromMilliseconds(500), options.RetryBaseDelay);
        Assert.Equal(TimeSpan.FromSeconds(5), options.RetryMaxDelay);
        Assert.Equal(100, options.MaxQueuedSamples);

        options.Validate(); // must not throw
    }

    public static TheoryData<string, Iec104ConnectionOptions> ValidBoundaryOptions => new()
    {
        { "Port minimum 1", new Iec104ConnectionOptions { Port = 1 } },
        { "Port maximum 65535", new Iec104ConnectionOptions { Port = 65535 } },
        { "CA minimum 1", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { CommonAddress = 1 } } },
        { "CA maximum 65535", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { CommonAddress = 65535 } } },
        { "IOA minimum 0", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { InformationObjectAddress = 0 } } },
        { "IOA maximum 65535", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { InformationObjectAddress = 65535 } } },
        { "Analog point", new Iec104ConnectionOptions { Point = PointCatalog.Analog } },
        { "Minimum positive timeouts (1 tick)", new Iec104ConnectionOptions
            {
                ConnectTimeout = TimeSpan.FromTicks(1),
                StartDtTimeout = TimeSpan.FromTicks(1),
                GiTimeout = TimeSpan.FromTicks(1),
                T3KeepAlive = TimeSpan.FromTicks(1),
                RetryBaseDelay = TimeSpan.FromTicks(1),
                RetryMaxDelay = TimeSpan.FromTicks(1),
            } },
        { "MaxRetries zero", new Iec104ConnectionOptions { MaxRetries = 0 } },
        { "MaxRetries large", new Iec104ConnectionOptions { MaxRetries = 100 } },
        { "RetryMaxDelay equals RetryBaseDelay", new Iec104ConnectionOptions
            {
                RetryBaseDelay = TimeSpan.FromMilliseconds(250),
                RetryMaxDelay = TimeSpan.FromMilliseconds(250),
            } },
        { "MaxQueuedSamples minimum 1", new Iec104ConnectionOptions { MaxQueuedSamples = 1 } },
    };

    [Theory]
    [MemberData(nameof(ValidBoundaryOptions))]
    public void ValidBoundaryOptions_PassValidation(string caseName, Iec104ConnectionOptions options)
    {
        var ex = Record.Exception(options.Validate);
        Assert.True(ex is null, $"{caseName}: expected valid but Validate threw {ex}");
    }

    public static TheoryData<string, Iec104ConnectionOptions> InvalidOptions => new()
    {
        { "Port zero", new Iec104ConnectionOptions { Port = 0 } },
        { "Port negative", new Iec104ConnectionOptions { Port = -1 } },
        { "Port above 65535", new Iec104ConnectionOptions { Port = 65536 } },
        { "CommonAddress zero", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { CommonAddress = 0 } } },
        { "CommonAddress negative", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { CommonAddress = -1 } } },
        { "CommonAddress above 65535", new Iec104ConnectionOptions { Point = PointCatalog.Analog with { CommonAddress = 65536 } } },
        { "IOA negative", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { InformationObjectAddress = -1 } } },
        { "IOA above 65535", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { InformationObjectAddress = 65536 } } },
        { "IOA 24-bit value outside phase-0 range", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { InformationObjectAddress = 0xFFFFFF } } },
        { "ConnectTimeout zero", new Iec104ConnectionOptions { ConnectTimeout = TimeSpan.Zero } },
        { "ConnectTimeout negative", new Iec104ConnectionOptions { ConnectTimeout = TimeSpan.FromMilliseconds(-5) } },
        { "ConnectTimeout infinite", new Iec104ConnectionOptions { ConnectTimeout = Timeout.InfiniteTimeSpan } },
        { "StartDtTimeout zero", new Iec104ConnectionOptions { StartDtTimeout = TimeSpan.Zero } },
        { "StartDtTimeout negative", new Iec104ConnectionOptions { StartDtTimeout = TimeSpan.FromTicks(-1) } },
        { "GiTimeout zero", new Iec104ConnectionOptions { GiTimeout = TimeSpan.Zero } },
        { "GiTimeout negative", new Iec104ConnectionOptions { GiTimeout = TimeSpan.FromSeconds(-1) } },
        { "T3KeepAlive zero", new Iec104ConnectionOptions { T3KeepAlive = TimeSpan.Zero } },
        { "T3KeepAlive negative", new Iec104ConnectionOptions { T3KeepAlive = TimeSpan.FromMilliseconds(-1) } },
        { "MaxRetries negative", new Iec104ConnectionOptions { MaxRetries = -1 } },
        { "RetryBaseDelay zero", new Iec104ConnectionOptions { RetryBaseDelay = TimeSpan.Zero } },
        { "RetryBaseDelay negative", new Iec104ConnectionOptions { RetryBaseDelay = TimeSpan.FromMilliseconds(-10) } },
        { "RetryMaxDelay negative", new Iec104ConnectionOptions { RetryMaxDelay = TimeSpan.FromMilliseconds(-1) } },
        { "RetryMaxDelay smaller than RetryBaseDelay", new Iec104ConnectionOptions
            {
                RetryBaseDelay = TimeSpan.FromSeconds(1),
                RetryMaxDelay = TimeSpan.FromMilliseconds(500),
            } },
        { "MaxQueuedSamples zero", new Iec104ConnectionOptions { MaxQueuedSamples = 0 } },
        { "MaxQueuedSamples negative", new Iec104ConnectionOptions { MaxQueuedSamples = -5 } },
        { "TypeId 36 with Digital value type", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { TypeId = 36 } } },
        { "TypeId 30 with Analog value type", new Iec104ConnectionOptions { Point = PointCatalog.Analog with { TypeId = 30 } } },
        { "TypeId 30 with Digital signal but Analog value type", new Iec104ConnectionOptions
            {
                Point = new PointConfiguration(PointCatalog.Analog.SignalId, 1, 1001, 30, ValueType.Analog),
            } },
        { "TypeId 36 with Analog signal but Digital value type", new Iec104ConnectionOptions
            {
                Point = new PointConfiguration(PointCatalog.Digital.SignalId, 1, 1001, 36, ValueType.Digital),
            } },
        { "TypeId unsupported 0", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { TypeId = 0 } } },
        { "TypeId unsupported 1 (M_SP_NA_1, no timestamp)", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { TypeId = 1 } } },
        { "TypeId unsupported 13 (M_ME_NC_1, no timestamp)", new Iec104ConnectionOptions { Point = PointCatalog.Analog with { TypeId = 13 } } },
        { "TypeId unsupported 45 (command)", new Iec104ConnectionOptions { Point = PointCatalog.Digital with { TypeId = 45 } } },
        { "TypeId unsupported 99", new Iec104ConnectionOptions { Point = PointCatalog.Analog with { TypeId = 99 } } },
    };

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void InvalidOptions_FailValidation_WithArgumentException(string caseName, Iec104ConnectionOptions options)
    {
        var ex = Record.Exception(options.Validate);

        Assert.True(ex is ArgumentException, $"{caseName}: expected ArgumentException/ArgumentOutOfRangeException but got {(ex is null ? "no exception" : ex.GetType().Name)}");
    }

    [Fact]
    public void Validate_IsRepeatable_AndDoesNotMutateOptions()
    {
        var invalid = new Iec104ConnectionOptions { Port = 0 };

        Assert.ThrowsAny<ArgumentException>(invalid.Validate);
        Assert.ThrowsAny<ArgumentException>(invalid.Validate);
        Assert.Equal(0, invalid.Port);

        var fixedOptions = invalid with { Port = 2404 };
        fixedOptions.Validate();
        Assert.ThrowsAny<ArgumentException>(invalid.Validate);
    }
}
