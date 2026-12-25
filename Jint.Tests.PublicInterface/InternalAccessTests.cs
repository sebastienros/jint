#nullable enable

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A test in this project proves that a third party can reach an API. A grant of internals would make every
/// such proof worthless without failing one of them.
/// </summary>
public class InternalAccessTests
{
    [Test]
    public void ThisProjectHasNoAccessToInternals()
    {
        InternalAccess.ShouldHaveNone(typeof(InternalAccessTests).Assembly);
    }
}
