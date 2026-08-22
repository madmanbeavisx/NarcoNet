using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

public class AtomicFileTests : IDisposable
{
    private readonly string _dir;

    public AtomicFileTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"AtomicFileTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }

        GC.SuppressFinalize(this);
    }

    private string Destination(string name = "AnyMod.dll") => Path.Combine(_dir, name);

    [Fact]
    public void Commit_PutsTheContentAtTheDestination()
    {
        string destination = Destination();

        using (AtomicFile file = AtomicFile.Begin(destination))
        {
            File.WriteAllText(file.PartPath, "new");
            file.Commit();
        }

        Assert.Equal("new", File.ReadAllText(destination));
    }

    [Fact]
    public void Commit_ReplacesWhatWasThere()
    {
        string destination = Destination();
        File.WriteAllText(destination, "old");

        using (AtomicFile file = AtomicFile.Begin(destination))
        {
            File.WriteAllText(file.PartPath, "new");
            file.Commit();
        }

        Assert.Equal("new", File.ReadAllText(destination));
    }

    /// <summary>
    ///     The point of the whole class: a download that dies partway leaves the installed file
    ///     exactly as it was, rather than truncated to whatever arrived.
    /// </summary>
    [Fact]
    public void AbandonedWrite_LeavesTheDestinationUntouched()
    {
        string destination = Destination();
        File.WriteAllText(destination, "the working copy");

        using (AtomicFile file = AtomicFile.Begin(destination))
        {
            File.WriteAllText(file.PartPath, "half a d");
            // No Commit — this is the interrupted download.
        }

        Assert.Equal("the working copy", File.ReadAllText(destination));
    }

    [Fact]
    public void AbandonedWrite_OnANewFile_LeavesNothingBehind()
    {
        string destination = Destination();

        using (AtomicFile file = AtomicFile.Begin(destination))
        {
            File.WriteAllText(file.PartPath, "half a d");
        }

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void PartFile_SitsBesideTheDestination()
    {
        // A rename across volumes is a copy, which would put the truncation window straight back.
        using AtomicFile file = AtomicFile.Begin(Destination());

        Assert.Equal(_dir, Path.GetDirectoryName(file.PartPath));
        Assert.EndsWith(NarcoNetConstants.PartExtension, file.PartPath, StringComparison.Ordinal);
    }

    [Fact]
    public void ConcurrentWritesToTheSameDestination_DoNotShareAPartFile()
    {
        using AtomicFile first = AtomicFile.Begin(Destination());
        using AtomicFile second = AtomicFile.Begin(Destination());

        Assert.NotEqual(first.PartPath, second.PartPath);
    }

    [Fact]
    public void Dispose_AfterCommit_DoesNotRemoveTheDestination()
    {
        string destination = Destination();

        AtomicFile file = AtomicFile.Begin(destination);
        File.WriteAllText(file.PartPath, "new");
        file.Commit();
        file.Dispose();

        Assert.Equal("new", File.ReadAllText(destination));
    }

    [Fact]
    public void AbandonedWrite_ThatNeverWroteAnything_IsHarmless()
    {
        using (AtomicFile file = AtomicFile.Begin(Destination()))
        {
            Assert.False(File.Exists(file.PartPath));
        }

        Assert.Empty(Directory.GetFiles(_dir));
    }
}
