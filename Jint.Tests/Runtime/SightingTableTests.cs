#nullable enable

using Jint.Collections;

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins what <see cref="SightingTable"/> promises the caches that use it: a hash is recognized the second time unless a
/// whole set of others came between.
/// </summary>
public class SightingTableTests
{
    // Four sets of four. The hashes 16, 32, 48, ... all belong to the first.
    private static SightingTable FourByFour() => new(setSize: 4, sets: 4);

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(-1)]
    [TestCase(int.MinValue)]
    public void AHashIsRecognizedFromItsSecondSighting(int hash)
    {
        var table = FourByFour();

        table.SeenBefore(hash).Should().BeFalse();
        table.SeenBefore(hash).Should().BeTrue();
        table.SeenBefore(hash).Should().BeTrue();
    }

    [Test]
    public void AsManyHashesInTurnAsASetHoldsAreAllRecognized()
    {
        var table = FourByFour();
        int[] hashes = [16, 32, 48, 64];
        hashes.Select(table.SetOf).Distinct().Should().ContainSingle();

        hashes.Select(table.SeenBefore).ToList().Should().AllBeEquivalentTo(false);
        hashes.Select(table.SeenBefore).ToList().Should().AllBeEquivalentTo(true);
    }

    [Test]
    public void AWholeSetOfOthersPushesASightingOutAndOneFewerDoesNot()
    {
        var table = FourByFour();
        table.SeenBefore(16);
        foreach (var other in new[] { 32, 48, 64 })
        {
            table.SeenBefore(other);
        }

        table.SeenBefore(16).Should().BeTrue();

        // The oldest goes first, whether or not it was recognized since.
        table.SeenBefore(80).Should().BeFalse();
        table.SeenBefore(16).Should().BeFalse();
    }

    [Test]
    public void HashesOfOtherSetsPushNothingOut()
    {
        var table = FourByFour();
        table.SeenBefore(16);
        for (var i = 1; i < 1000; i++)
        {
            var other = i * 16 + 4;
            table.SetOf(other).Should().NotBe(table.SetOf(16));
            table.SeenBefore(other);
        }

        table.SeenBefore(16).Should().BeTrue();
    }

    [Test]
    public void ATableOfOneSetRecognizesAnyHashesInTurn()
    {
        var table = new SightingTable(setSize: 8);
        var hashes = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid().GetHashCode()).Distinct().ToList();

        hashes.Select(table.SeenBefore).ToList().Should().AllBeEquivalentTo(false);
        hashes.Select(table.SeenBefore).ToList().Should().AllBeEquivalentTo(true);
    }
}
