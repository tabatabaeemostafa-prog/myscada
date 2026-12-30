using Scada.Core;
using Scada.Simulator.Application;
using Scada.Simulator.Domain;
using Scada.Simulator.Tests.Support;
using Xunit;
using ValueType = Scada.Core.ValueType;

namespace Scada.Simulator.Tests;

public class DomainTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    private static SignalStateStore StoreWith(params SimulatorSignalDefinition[] definitions)
        => new(definitions.Select(d => new SignalState(d, d.InitialValue, d.InitialQuality, BaseTime, BaseTime, BaseTime)));

    [Fact]
    public void Digital_ChangeFalseToTrue_ThenTrueToFalse_CreatesChangeEventsWithTimestamps()
    {
        SimulatorSignalDefinition definition = ConfigFactory.Digital(1001, initialValue: false);
        var store = StoreWith(definition);
        var clock = new FixedTimeProvider(BaseTime.AddTicks(12_345_678)); // +1.2345678s; sub-millisecond ticks are truncated

        SignalChange up = store.Apply(definition.SignalId, SignalValue.FromDigital(true), SignalQualitySelection.Good, clock.GetUtcNow(), SignalChangeCause.User);
        Assert.Equal(SignalChangeCause.User, up.Cause);
        Assert.Equal(ValueType.Digital, up.State.Value.Type);
        Assert.True(up.State.Value.Digital);
        Assert.False(up.PreviousValue.Digital);
        Assert.Equal(SignalQualitySelection.Good, up.State.Quality);
        Assert.Equal(TimeSpan.Zero, up.ChangedAt.Offset);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 10, 0, 1, 234, TimeSpan.Zero), up.ChangedAt);
        Assert.Equal(up.ChangedAt, up.State.SourceTimestamp);
        Assert.Equal(up.ChangedAt, up.State.LastChangedAt);
        Assert.Equal(up.ChangedAt, up.State.LastUpdatedAt);

        clock.UtcNow = BaseTime.AddSeconds(5);
        SignalChange down = store.Apply(definition.SignalId, SignalValue.FromDigital(false), SignalQualitySelection.Good, clock.GetUtcNow(), SignalChangeCause.User);
        Assert.False(down.State.Value.Digital);
        Assert.True(down.PreviousValue.Digital);
        Assert.Equal(BaseTime.AddSeconds(5), down.ChangedAt);

        Assert.True(store.TryGet(definition.SignalId, out SignalState current));
        Assert.False(current.Value.Digital);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void Analog_ValidValue_IsRoundedToConfiguredDecimals()
    {
        SimulatorSignalDefinition definition = ConfigFactory.Analog(2001, decimals: 2, min: 0, max: 1000);
        var store = StoreWith(definition);

        SignalChange change = store.Apply(
            definition.SignalId,
            SignalValue.FromAnalog(12.345),
            SignalQualitySelection.Good,
            BaseTime,
            SignalChangeCause.User);

        Assert.Equal(ValueType.Analog, change.State.Value.Type);
        Assert.Equal(12.35, change.State.Value.Analog, 10);
        Assert.Equal(0d, change.PreviousValue.Analog, 10);
        Assert.Equal(12.35, SimulatorConfigValidator.ParseAnalogInput(definition, " 12.345 "), 10);
        Assert.Equal(7.5, SimulatorConfigValidator.ParseAnalogInput(definition, "7.5"), 10);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("1e39")]
    [InlineData("1000.01")]
    [InlineData("-0.01")]
    public void Analog_InvalidText_IsRejectedWithoutChangingState(string input)
    {
        SimulatorSignalDefinition definition = ConfigFactory.Analog(2001, min: 0, max: 1000);
        var store = StoreWith(definition);

        SignalValidationException ex = Assert.Throws<SignalValidationException>(() =>
            store.Apply(
                definition.SignalId,
                SignalValue.FromAnalog(SimulatorConfigValidator.ParseAnalogInput(definition, input)),
                SignalQualitySelection.Good,
                BaseTime,
                SignalChangeCause.User));

        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        Assert.True(store.TryGet(definition.SignalId, out SignalState state));
        Assert.Equal(0d, state.Value.Analog, 10);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1000.0001)]
    [InlineData(-0.0001)]
    [InlineData(1e39)]
    public void Analog_InvalidNumericValue_IsRejectedByStore(double value)
    {
        SimulatorSignalDefinition definition = ConfigFactory.Analog(2001, min: 0, max: 1000);
        var store = StoreWith(definition);

        Assert.Throws<SignalValidationException>(() =>
            store.Apply(definition.SignalId, SignalValue.FromAnalog(value), SignalQualitySelection.Good, BaseTime, SignalChangeCause.User));

        Assert.True(store.TryGet(definition.SignalId, out SignalState state));
        Assert.Equal(0d, state.Value.Analog, 10);
    }

    [Fact]
    public void Quality_Change_CreatesChangeEventAndPreservesPresetName()
    {
        SimulatorSignalDefinition definition = ConfigFactory.Digital(1001);
        var store = StoreWith(definition);

        var expectedFlags = new Dictionary<string, SignalQuality>
        {
            ["Good"] = SignalQuality.Good,
            ["Bad"] = SignalQuality.Invalid,
            ["Uncertain"] = SignalQuality.NotTopical,
            ["CommunicationLost"] = SignalQuality.Invalid | SignalQuality.NotTopical,
            ["Stale"] = SignalQuality.NotTopical,
            ["Substituted"] = SignalQuality.Substituted,
            ["OutOfRange"] = SignalQuality.Overflow,
        };

        Assert.Equal(7, SignalQualitySelection.Presets.Count);
        foreach ((string name, SignalQuality flags) in expectedFlags)
        {
            SignalQualitySelection selection = SignalQualitySelection.Parse(name);
            Assert.Equal(flags, selection.Flags);
            Assert.Equal(name, selection.Name);

            SignalChange change = store.Apply(definition.SignalId, SignalValue.FromDigital(true), selection, BaseTime.AddSeconds(1), SignalChangeCause.User);
            Assert.Equal(name, change.State.Quality.Name);
            Assert.Equal(flags, change.State.Quality.Flags);
            Assert.True(change.State.Value.Digital);
        }

        Assert.Equal(SignalQuality.Invalid | SignalQuality.NotTopical, SignalQualitySelection.Parse("invalid, nottopical").Flags);
        Assert.Throws<SignalValidationException>(() => SignalQualitySelection.Parse("bogus"));
    }

    [Fact]
    public void DigitalDisplay_MapsOpenClosedAndParsesAliases()
    {
        Assert.Equal("OPEN (False)", DigitalDisplay.Format(false));
        Assert.Equal("CLOSED (True)", DigitalDisplay.Format(true));
        Assert.True(DigitalDisplay.TryParse("OPEN (False)", out bool open));
        Assert.False(open);
        Assert.True(DigitalDisplay.TryParse("CLOSED (True)", out bool closed));
        Assert.True(closed);
        Assert.True(DigitalDisplay.TryParse("open", out bool openAlias));
        Assert.False(openAlias);
        Assert.True(DigitalDisplay.TryParse("ON", out bool on));
        Assert.True(on);
        Assert.False(DigitalDisplay.TryParse("maybe", out _));
    }

    [Fact]
    public void Validation_DuplicateSignalId_IsRejectedWithSignalContext()
    {
        SimulatorConfig config = ConfigFactory.Config(
        [
            ConfigFactory.Digital(1001, "RTU-001.DUP"),
            ConfigFactory.Analog(2001, "RTU-001.DUP"),
        ]);

        SimulatorConfigurationException ex = Assert.Throws<SimulatorConfigurationException>(() => SimulatorConfigValidator.Validate(config));
        Assert.Contains("duplicate signalId 'RTU-001.DUP'", ex.Message);
        Assert.Contains("ca=", ex.Message);
        Assert.Contains("ioa=", ex.Message);
        Assert.Contains("typeId=", ex.Message);
    }

    [Fact]
    public void Validation_DuplicateCaAndIoa_IsRejectedWithSignalIdCaIoaTypeId()
    {
        SimulatorConfig config = ConfigFactory.Config(
        [
            ConfigFactory.Digital(1001, "RTU-001.FIRST"),
            ConfigFactory.Digital(1001, "RTU-001.SECOND"),
        ]);

        SimulatorConfigurationException ex = Assert.Throws<SimulatorConfigurationException>(() => SimulatorConfigValidator.Validate(config));
        Assert.Contains("duplicate (CA, IOA)", ex.Message);
        Assert.Contains("signalId='RTU-001.SECOND'", ex.Message);
        Assert.Contains("signalId='RTU-001.FIRST'", ex.Message);
        Assert.Contains("ca=1, ioa=1001, typeId=30", ex.Message);
    }

    [Theory]
    [InlineData(SignalKind.Digital, 36)]
    [InlineData(SignalKind.Analog, 30)]
    [InlineData(SignalKind.Digital, 1)]
    public void Validation_KindAndTypeIdMismatch_IsRejected(SignalKind kind, int typeId)
    {
        var signal = new SimulatorSignalDefinition(
            "RTU-001.BAD",
            "Bad",
            kind,
            1,
            kind == SignalKind.Digital ? 1001 : 2001,
            typeId,
            kind == SignalKind.Digital ? SignalValue.FromDigital(false) : SignalValue.FromAnalog(1),
            kind == SignalKind.Analog ? 0 : null,
            kind == SignalKind.Analog ? 10 : null,
            2,
            SignalQualitySelection.Good,
            true);
        SimulatorConfig config = ConfigFactory.Config([signal]);

        SimulatorConfigurationException ex = Assert.Throws<SimulatorConfigurationException>(() => SimulatorConfigValidator.Validate(config));
        Assert.Contains("incompatible kind/typeId", ex.Message);
        Assert.Contains("signalId='RTU-001.BAD'", ex.Message);
        Assert.Contains("ca=1", ex.Message);
        Assert.Contains($"ioa={(kind == SignalKind.Digital ? 1001 : 2001)}", ex.Message);
        Assert.Contains($"typeId={typeId}", ex.Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0x1000000)]
    [InlineData(int.MaxValue)]
    public void Validation_InvalidIoa_IsRejectedWithoutCrash(int ioa)
    {
        SimulatorConfig config = ConfigFactory.Config([ConfigFactory.Digital(ioa, "RTU-001.BADIOA")]);

        SimulatorConfigurationException ex = Assert.Throws<SimulatorConfigurationException>(() => SimulatorConfigValidator.Validate(config));
        Assert.Contains("invalid information object address", ex.Message);
        Assert.Contains("signalId='RTU-001.BADIOA'", ex.Message);
        Assert.Contains("ca=1", ex.Message);
        Assert.Contains($"ioa={ioa}", ex.Message);
        Assert.Contains("typeId=30", ex.Message);
    }

    [Fact]
    public void Validation_SignalOutsideKindRange_IsRejected()
    {
        SimulatorConfig config = ConfigFactory.Config([ConfigFactory.Digital(2001, "RTU-001.WRONG.RANGE")]);

        SimulatorConfigurationException ex = Assert.Throws<SimulatorConfigurationException>(() => SimulatorConfigValidator.Validate(config));
        Assert.Contains("address outside digital range", ex.Message);
        Assert.Contains("signalId='RTU-001.WRONG.RANGE'", ex.Message);
        Assert.Contains("ioa=2001", ex.Message);
        Assert.Contains("ca=1, ioa=1001..1999", ex.Message);
    }

    [Fact]
    public void Validation_DigitalAndAnalogRangesMustNotOverlapOnSameCommonAddress()
    {
        var ranges = new SimulatorAddressRanges(
            new SignalAddressRange(1, 1000, 2000),
            new SignalAddressRange(1, 2000, 3000));
        SimulatorConfig config = ConfigFactory.Config([ConfigFactory.Digital(1001), ConfigFactory.Analog(2501)], ranges: ranges);

        SimulatorConfigurationException ex = Assert.Throws<SimulatorConfigurationException>(() => SimulatorConfigValidator.Validate(config));
        Assert.Contains("overlaps", ex.Message);
    }

    [Fact]
    public void Validation_AnalogInitialValueOutsideRangeOrInvalidDecimals_IsRejected()
    {
        SimulatorConfig outOfRange = ConfigFactory.Config([ConfigFactory.Analog(2001, initialValue: 5000, min: 0, max: 1000)]);
        SimulatorConfigurationException ex = Assert.Throws<SimulatorConfigurationException>(() => SimulatorConfigValidator.Validate(outOfRange));
        Assert.Contains("outside the allowed range", ex.Message);

        SimulatorConfig badDecimals = ConfigFactory.Config([ConfigFactory.Analog(2001, decimals: 7)]);
        SimulatorConfigurationException ex2 = Assert.Throws<SimulatorConfigurationException>(() => SimulatorConfigValidator.Validate(badDecimals));
        Assert.Contains("decimals must be between 0 and 6", ex2.Message);
    }

    [Fact]
    public void DefaultConfig_UsesSeparateDefaultRangesAndRequiredTypes()
    {
        SimulatorConfig config = SimulatorConfig.CreateDefault();
        SimulatorConfigValidator.Validate(config);

        Assert.Equal(2, config.Signals.Count);
        SimulatorSignalDefinition digital = Assert.Single(config.Signals, s => s.Kind == SignalKind.Digital);
        SimulatorSignalDefinition analog = Assert.Single(config.Signals, s => s.Kind == SignalKind.Analog);

        Assert.Equal(1, digital.CommonAddress);
        Assert.Equal(1001, digital.Ioa);
        Assert.Equal(30, digital.TypeId);
        Assert.Equal(1, analog.CommonAddress);
        Assert.Equal(2001, analog.Ioa);
        Assert.Equal(36, analog.TypeId);
        Assert.True(config.AddressRanges.Digital.Contains(1, 1001));
        Assert.False(config.AddressRanges.Digital.Contains(1, 2001));
        Assert.True(config.AddressRanges.Analog.Contains(1, 2001));
        Assert.False(config.AddressRanges.Analog.Contains(1, 1001));
    }

    [Fact]
    public async Task DisabledSignal_IsRejectedByStoreAndService()
    {
        SimulatorSignalDefinition definition = ConfigFactory.Digital(1001, "RTU-001.DISABLED", enabled: false);
        var store = StoreWith(definition);

        SignalValidationException ex = Assert.Throws<SignalValidationException>(() =>
            store.Apply(definition.SignalId, SignalValue.FromDigital(true), SignalQualitySelection.Good, BaseTime, SignalChangeCause.User));
        Assert.Contains("disabled", ex.Message, StringComparison.OrdinalIgnoreCase);

        using var temp = new TempDir("disabled");
        string configPath = temp.Combine("config", "simulator.config.json");
        string statePath = temp.Combine("state", "simulator.state.json");
        var configStore = new Scada.Simulator.Storage.SimulatorConfigStore();
        await configStore.SaveAsync(configPath, ConfigFactory.Config([definition]));

        await using var service = new SimulatorApplicationService(new SimulatorServiceOptions { ConfigPath = configPath, StatePath = statePath });
        await service.InitializeAsync(autoStart: false);
        Assert.Throws<SignalValidationException>(() => service.ApplyDigital("RTU-001.DISABLED", true));
        Assert.False(service.GetStatus().IsRunning);
        Assert.Equal(0, service.GetStatus().ActiveSignalCount);
        Assert.Equal(1, service.GetStatus().TotalSignalCount);
    }
}
