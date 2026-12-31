using System.Reflection;
using Scada.Core;
using Scada.Protocol.Iec104;
using Xunit;

namespace Scada.Protocol.Iec104.Tests.Protocol;

/// <summary>
/// Security-negative architecture guards: the client surface is read-only (no command/write/setpoint API) and
/// <c>Scada.Core</c> stays independent of the IEC 104 protocol library.
/// </summary>
public class ReadOnlySurfaceTests
{
    private static readonly string[] ForbiddenFragments =
    [
        "Command", "Write", "Setpoint", "SetPoint", "Control", "Execute", "Operate", "SetValue",
    ];

    [Fact]
    public void ISignalClient_ExposesNoCommandOrWriteMethod()
    {
        var methods = typeof(ISignalClient).GetMethods(BindingFlags.Public | BindingFlags.Instance);

        Assert.DoesNotContain(methods, m => IsForbidden(m.Name));
    }

    [Fact]
    public void Iec104ClientAdapter_PublicSurface_ExposesNoCommandOrWriteMethod()
    {
        var methods = typeof(Iec104ClientAdapter)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName);

        Assert.DoesNotContain(methods, m => IsForbidden(m.Name));
    }

    [Fact]
    public void Iec104SignalServer_PublicSurface_ExposesNoCommandOrWriteMethod()
    {
        var methods = typeof(Iec104SignalServer)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName);

        Assert.DoesNotContain(methods, m => IsForbidden(m.Name));
    }

    [Fact]
    public void Iec104EndpointClientAndDecoder_PublicSurfaces_ExposeNoCommandOrWriteMethod()
    {
        var endpointMethods = typeof(Iec104EndpointClient)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName);
        var decoderMethods = typeof(Iec104ClientDecoder)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName);

        Assert.DoesNotContain(endpointMethods, m => IsForbidden(m.Name));
        Assert.DoesNotContain(decoderMethods, m => IsForbidden(m.Name));
    }

    [Fact]
    public void ScadaCore_DoesNotReferenceTheIec104ProtocolLibrary()
    {
        var referenced = typeof(SignalId).Assembly.GetReferencedAssemblies();

        Assert.DoesNotContain(
            referenced,
            r => r.Name is not null && r.Name.Contains("60870", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsForbidden(string name)
        => ForbiddenFragments.Any(fragment => name.Contains(fragment, StringComparison.OrdinalIgnoreCase));
}
