using System.Globalization;
using Scada.Simulator.Domain;

namespace Scada.RtuSimulator.ViewModels;

/// <summary>One row of the dynamic signal list; refreshed in place whenever the signal state changes.</summary>
public sealed class SignalRowViewModel : ObservableObject
{
    private SignalState _state;

    public SignalRowViewModel(SignalState state)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
    }

    public SignalState State => _state;

    public string SignalId => _state.Definition.SignalId;

    public string DisplayName => _state.Definition.DisplayName;

    public SignalKind Kind => _state.Definition.Kind;

    public bool IsDigital => Kind == SignalKind.Digital;

    public bool IsAnalog => Kind == SignalKind.Analog;

    public string KindText => _state.Definition.KindText;

    public string ValueText => FormatValue(_state);

    public string AnalogInputText => _state.Value.Analog.ToString(
        "F" + _state.Definition.Decimals.ToString(CultureInfo.InvariantCulture),
        CultureInfo.InvariantCulture);

    public bool Enabled => _state.Definition.Enabled;

    public string EnabledText => Enabled ? "Enabled" : "Disabled";

    public string QualityName => _state.Quality.Name;

    public int CommonAddress => _state.Definition.CommonAddress;

    public int Ioa => _state.Definition.Ioa;

    public int TypeId => _state.Definition.TypeId;

    public string SourceTimestampText => FormatTimestamp(_state.SourceTimestamp);

    public string UpdatedTimestampText => FormatTimestamp(_state.LastUpdatedAt);

    public string LastChangedText => FormatTimestamp(_state.LastChangedAt);

    public void Update(SignalState state)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        OnAllPropertiesChanged();
    }

    /// <summary>Case-insensitive search across the visible identity/address/value fields plus the kind filter.</summary>
    public bool Matches(string? search, string? kindFilter)
    {
        if (!string.IsNullOrEmpty(kindFilter) &&
            !string.Equals(kindFilter, "All", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(kindFilter, KindText, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(search))
            return true;

        string term = search.Trim();
        return Contains(SignalId, term)
               || Contains(DisplayName, term)
               || Contains(KindText, term)
               || Contains(ValueText, term)
               || Contains(QualityName, term)
               || Contains(EnabledText, term)
               || Contains(Ioa.ToString(CultureInfo.InvariantCulture), term)
               || Contains(CommonAddress.ToString(CultureInfo.InvariantCulture), term)
               || Contains(TypeId.ToString(CultureInfo.InvariantCulture), term);
    }

    public static string FormatValue(SignalState state)
    {
        if (state.Definition.Kind == SignalKind.Digital)
            return DigitalDisplay.Format(state.Value.Digital);

        return state.Value.Analog.ToString(
            "F" + state.Definition.Decimals.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture);
    }

    public static string FormatTimestamp(DateTimeOffset timestamp)
        => timestamp.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static bool Contains(string source, string term)
        => source.Contains(term, StringComparison.OrdinalIgnoreCase);
}
