using NarcoNet.Utilities;

namespace NarcoNet.Tests.Unit;

public class ClientCompatibilityTests
{
    [Theory]
    [InlineData("1.1.0", true)]
    [InlineData("0.9.9", true)]
    [InlineData("1.1", true)]
    [InlineData("1.2.0", false)]
    [InlineData("1.2.1", false)]
    [InlineData("1.4.4", false)]
    [InlineData("2.0.0", false)]
    public void ComparedAgainstTheFloor(string reported, bool expected)
    {
        Assert.Equal(expected, ClientCompatibility.IsTooOld(reported, "1.2.0"));
    }

    /// <summary>
    ///     BepInEx renders a version with four parts and the standalone client with three. Comparing
    ///     <see cref="Version"/> objects directly makes "1.2.0" older than "1.2.0.0", because an
    ///     absent revision is -1 — which would gate a current client for how it spelled itself.
    /// </summary>
    [Theory]
    [InlineData("1.2.0")]
    [InlineData("1.2.0.0")]
    [InlineData("1.2")]
    [InlineData(" 1.2.0 ")]
    public void TheFloorItself_IsNeverTooOld_HoweverItIsSpelled(string reported)
    {
        Assert.False(ClientCompatibility.IsTooOld(reported, "1.2.0"));
    }

    /// <summary>
    ///     Withholding everything from a client we cannot place would strand it with no way back,
    ///     and being unable to place it is not evidence that it is old.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-version")]
    [InlineData("1.x.0")]
    public void AClientWeCannotPlace_IsTreatedAsCurrent(string? reported)
    {
        Assert.False(ClientCompatibility.IsTooOld(reported, "1.2.0"));
    }

    [Fact]
    public void AFloorWeCannotParse_GatesNobody()
    {
        // Our own bug must not cost every client its sync.
        Assert.False(ClientCompatibility.IsTooOld("0.1.0", "nonsense"));
    }

    [Fact]
    public void TheShippedFloor_IsUsedByDefault()
    {
        Assert.False(ClientCompatibility.IsTooOld(NarcoNetConstants.MinimumCompatibleClient));
        Assert.True(ClientCompatibility.IsTooOld("0.0.1"));
    }
}
