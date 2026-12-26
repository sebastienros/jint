#nullable enable

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What an object of the script becomes where .NET expects a class of the host: its entries set the members of a new
/// instance.
/// </summary>
public class HostObjectArgumentTests
{
    public class Settings
    {
        public const int Limit = 5;

        public static string? Shared { get; set; }

        public static string Origin { get; } = "host";

        public static int Count;

        public string? Name { get; set; }

        public int Rank;
    }

    public sealed class Host
    {
        public string Take(Settings settings) => $"name {settings.Name}, rank {settings.Rank}";
    }

    [Theory]
    [InlineData("shared: 'x'")]
    [InlineData("Shared: 'x'")]
    [InlineData("count: 6")]
    [InlineData("Count: 6")]
    // these two ended Evaluate with the exception of reflection, which cannot set them
    [InlineData("origin: 'x'")]
    [InlineData("limit: 6")]
    public void AnObjectSetsNoStaticMember(string entry)
    {
        var engine = new Engine();
        engine.SetValue("host", new Host());

        try
        {
            engine.Evaluate($"host.Take({{ name: 'n', rank: 2, {entry} }})").AsString().Should().Be("name n, rank 2");

            Settings.Shared.Should().BeNull();
            Settings.Count.Should().Be(0);
        }
        finally
        {
            // what a failure leaves behind would fail the other cases too
            Settings.Shared = null;
            Settings.Count = 0;
        }
    }
}
