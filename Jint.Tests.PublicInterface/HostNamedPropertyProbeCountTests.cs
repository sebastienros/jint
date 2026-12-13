#nullable enable

using Jint.Native.Object;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What one operation costs a host record built on <see cref="NamedPropertyObject"/>, counted in calls to the
/// hooks the host itself wrote. The sibling of <see cref="HostObjectProbeCountTests"/>, which measures the
/// same thing for a hand-written <see cref="ObjectInstance"/> subclass in <c>GetOwnProperty</c> calls.
///
/// <para>
/// The two metrics meet at <see cref="HostNamedRecord.FlagReads"/>. A name's attributes are needed at exactly
/// two moments — building a <c>PropertyDescriptor</c>, and answering an <c>OwnPropertyProbe</c> — so a
/// scenario that reads no flags built neither. That is the headline: <b>every read row below costs zero
/// descriptors and zero probes</b>, which is the column the hand-written host reaches only by finding, and
/// correctly implementing, <c>TryGetOwnPropertyValue</c>. Here it is what deriving from the base class gives
/// you.
/// </para>
///
/// <para>
/// The value-hook column is uniformly <b>one</b>, and the row that used to break that pattern is worth reading
/// twice. A name absent <em>everywhere</em> used to cost <b>two</b> <c>TryGetNamedValue</c> calls: the first
/// established the own miss, the interpreter then found nothing on the direct prototype either and fell back
/// to the full <c>ObjectInstance.Get</c>, which re-established the same miss on the way to the prototype walk.
/// This class said of that row that removing it meant changing the interpreter's shared own-miss fallback
/// rather than anything here, and that is what happened: the member lane walks the prototype chain itself now,
/// so a miss it has already established is not established again.
/// </para>
///
/// <para>
/// Jint's host-contract verifiers re-derive every one of these answers through <c>GetOwnProperty</c> and
/// compare, so they cost hook calls of their own. The unverified column is the one an embedder pays and the
/// one every cost claim is about; never quote a verified figure as a cost.
/// </para>
///
/// <para>
/// The counts are assertions about behaviour rather than about desirability. Update them deliberately — a
/// silent change in either direction is what this test exists to catch.
/// </para>
/// </summary>
public class HostNamedPropertyProbeCountTests
{
    /// <summary>What one operation costs, in calls to each of the three host hooks.</summary>
    private readonly record struct HookCalls(int Values, int Existence, int Flags);

    private static HookCalls Measure(string script, out Engine engine, bool withPrototypeMember = false)
    {
        engine = new Engine();
        var host = new HostNamedRecord(engine);
        host.Add("alpha", "value-of-alpha");
        host.Add("beta", "value-of-beta");
        engine.SetValue("host", host);

        if (withPrototypeMember)
        {
            engine.Execute("Object.prototype.inherited = 'from-prototype';");
        }

        host.ResetCounters();
        engine.Evaluate(script);

        return new HookCalls(host.ValueReads, host.ExistenceProbes, host.FlagReads);
    }

    private static HookCalls Expected(HookCalls unverified, HookCalls verified)
        => HostContractVerificationSwitch.Enabled ? verified : unverified;

    [Test]
    public void AnOwnNameReadCostsOneValueProjectionAndNoDescriptor()
    {
        var calls = Measure("host.alpha;", out var engine);

        engine.Evaluate("host.alpha").Should().Be("value-of-alpha");
        calls.Should().Be(Expected(
            unverified: new HookCalls(Values: 1, Existence: 0, Flags: 0),
            verified: new HookCalls(Values: 5, Existence: 0, Flags: 3)));
    }

    [Test]
    public void EachReadCostsItsOwnProjection()
    {
        var calls = Measure("host.alpha; host.beta; host.alpha;", out _);

        // Nothing is cached across reads for a host receiver, in this column or any other.
        calls.Should().Be(Expected(
            unverified: new HookCalls(Values: 3, Existence: 0, Flags: 0),
            verified: new HookCalls(Values: 15, Existence: 0, Flags: 9)));
    }

    [Test]
    public void ANameAbsentEverywhereCostsOneProjection()
    {
        var calls = Measure("host.missing;", out var engine);

        engine.Evaluate("host.missing").Should().BeUndefined();

        // One projection establishes the own miss and the walk continues from there, so an absent name now
        // costs exactly what a present one does. Still no descriptor and no probe.
        calls.Should().Be(Expected(
            unverified: new HookCalls(Values: 1, Existence: 0, Flags: 0),
            verified: new HookCalls(Values: 5, Existence: 0, Flags: 0)));
    }

    [Test]
    public void ANameOnThePrototypeCostsOneProjection()
    {
        var calls = Measure("host.inherited;", out var engine, withPrototypeMember: true);

        engine.Evaluate("host.inherited").Should().Be("from-prototype");

        // The own miss has to be re-established on every read — a projection that starts carrying the name
        // must shadow the prototype from the very next one — and the projection answers that for free.
        calls.Should().Be(Expected(
            unverified: new HookCalls(Values: 1, Existence: 0, Flags: 0),
            verified: new HookCalls(Values: 5, Existence: 0, Flags: 0)));
    }

    [Test]
    public void AMemberCallBaseCostsOneProjection()
    {
        var calls = Measure("host.alpha.toUpperCase();", out var engine);

        engine.Evaluate("host.alpha.toUpperCase()").Should().Be("VALUE-OF-ALPHA");

        // The base of a member call (`host.alpha`) is read through the member-read lane, like any other property
        // read, so unverified it costs the one projection an own-name read costs. With verification on it
        // costs what that row costs, 5 projections and 3 flag reads: the lane's verifier re-derives the read
        // through GetOwnProperty, which builds the descriptor — and so reads the flags. The `.toUpperCase()`
        // that follows is a string method and asks the host for nothing. (The base used to resolve straight
        // through ObjectInstance.Get, which no verifier of that lane saw: 2 projections and 1 flag read.)
        calls.Should().Be(Expected(
            unverified: new HookCalls(Values: 1, Existence: 0, Flags: 0),
            verified: new HookCalls(Values: 5, Existence: 0, Flags: 3)));
    }

    [Test]
    public void AnExistenceQuestionProjectsNoValue()
    {
        var calls = Measure("'alpha' in host;", out _);

        // The existence hook answers it, and the one flag read is the probe deciding enumerable from
        // non-enumerable. No value is produced to be discarded.
        calls.Should().Be(Expected(
            unverified: new HookCalls(Values: 0, Existence: 1, Flags: 1),
            verified: new HookCalls(Values: 1, Existence: 1, Flags: 1)));
    }

    [Test]
    public void KeyEnumerationProjectsNoValues()
    {
        var calls = Measure("Object.keys(host);", out var engine);

        engine.Evaluate("Object.keys(host).join()").Should().Be("alpha,beta");

        // One probe and one flag read per name — the filter Object.keys needs — and not one value projected.
        calls.Should().Be(Expected(
            unverified: new HookCalls(Values: 0, Existence: 2, Flags: 2),
            verified: new HookCalls(Values: 4, Existence: 2, Flags: 2)));
    }
}
