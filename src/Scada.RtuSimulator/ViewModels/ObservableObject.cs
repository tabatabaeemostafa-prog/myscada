using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Scada.RtuSimulator.ViewModels;

/// <summary>Minimal BCL-only INotifyPropertyChanged base so ViewModels can be unit-tested without Avalonia.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <summary>Raises PropertyChanged for every property (null/empty property name convention).</summary>
    protected void OnAllPropertiesChanged()
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
