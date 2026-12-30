namespace Scada.Simulator.Domain;

/// <summary>Configuration file is missing required data, has an unsupported schema or violates the address/type rules.</summary>
public sealed class SimulatorConfigurationException : Exception
{
    public SimulatorConfigurationException(string message)
        : base(message)
    {
    }

    public SimulatorConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A requested value or quality change violates the signal definition (non-numeric, NaN, out of range, disabled, ...).</summary>
public sealed class SignalValidationException : Exception
{
    public SignalValidationException(string message)
        : base(message)
    {
    }
}

/// <summary>The requested signal id is not part of the loaded configuration.</summary>
public sealed class SignalNotFoundException : Exception
{
    public SignalNotFoundException(string signalId)
        : base($"Signal '{signalId}' does not exist in the loaded configuration.")
    {
        SignalId = signalId;
    }

    public string SignalId { get; }
}

/// <summary>A simulator.state.json document is syntactically valid JSON but violates the state schema.</summary>
public sealed class SimulatorStateFormatException : Exception
{
    public SimulatorStateFormatException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>File storage failed (permission denied, disk full, IO error, corrupt path, ...). The original file is left intact.</summary>
public sealed class StorageException : Exception
{
    public StorageException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
