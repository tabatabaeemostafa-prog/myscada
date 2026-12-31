using Scada.Core;

namespace Scada.ConsoleClient;

/// <summary>
/// Endpoint-scoped structured log decorator. Every warning/error entry always carries the complete contracted
/// field set (level, event_name, endpoint_id, type_id, cause_of_transmission, test_flag, negative_flag,
/// common_address, ioa, signal_id, expected_kind, actual_kind, expected_type_ids, actual_type_id, reason).
/// Caller-provided values take precedence over the placeholders; missing fields are filled with "n/a".
/// </summary>
internal sealed class EndpointPhase0Log : IPhase0Log
{
    private static readonly string[] RequiredKeys =
    [
        "endpoint_id",
        "type_id",
        "cause_of_transmission",
        "test_flag",
        "negative_flag",
        "common_address",
        "ioa",
        "signal_id",
        "expected_kind",
        "actual_kind",
        "expected_type_ids",
        "actual_type_id",
        "reason",
    ];

    private readonly IPhase0Log _inner;
    private readonly string _endpointId;

    public EndpointPhase0Log(IPhase0Log inner, string endpointId)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _endpointId = endpointId ?? throw new ArgumentNullException(nameof(endpointId));
    }

    public void Info(string eventName, IReadOnlyDictionary<string, object?> fields)
        => _inner.Info(eventName, WithEndpoint(fields));

    public void Warn(string eventName, IReadOnlyDictionary<string, object?> fields)
        => _inner.Warn(eventName, Complete("warn", eventName, fields));

    public void Error(string eventName, Exception? ex, IReadOnlyDictionary<string, object?> fields)
        => _inner.Error(eventName, ex, Complete("error", eventName, fields));

    private Dictionary<string, object?> WithEndpoint(IReadOnlyDictionary<string, object?>? fields)
    {
        var result = fields is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal)
            : new Dictionary<string, object?>(fields, StringComparer.Ordinal);
        result["endpoint_id"] = _endpointId;
        return result;
    }

    private Dictionary<string, object?> Complete(
        string level,
        string eventName,
        IReadOnlyDictionary<string, object?>? fields)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["level"] = level,
            ["event_name"] = eventName,
            ["endpoint_id"] = _endpointId,
        };
        foreach (string key in RequiredKeys)
        {
            if (key == "endpoint_id")
                continue;
            result[key] = "n/a";
        }

        if (fields is not null)
        {
            foreach (KeyValuePair<string, object?> field in fields)
                result[field.Key] = field.Value;
        }

        result["level"] = level;
        result["event_name"] = eventName;
        result["endpoint_id"] = _endpointId;
        return result;
    }
}
