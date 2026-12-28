namespace Scada.Phase0.IntegrationTests.Support;

/// <summary>Creates a fresh, empty directory under the temp path and removes it on dispose (best effort).</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir(string label = "run")
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "scada-phase0-tests",
            label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>Returns all filesystem entries (files and subdirectories) currently in the directory.</summary>
    public string[] Entries()
        => Directory.Exists(Path) ? Directory.GetFileSystemEntries(Path) : [];

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
