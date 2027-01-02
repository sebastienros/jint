#nullable enable

using System.Globalization;
using Jint.Tests;

// Outside every namespace, so that it runs after all tests of the assembly.

/// <summary>Fails a run with <see cref="CompilationSwitch"/> on that compiled too few functions.</summary>
[SetUpFixture]
public sealed class CompilationFloor
{
    [OneTimeTearDown]
    public void EnoughFunctionsWereCompiled()
    {
        if (!CompilationSwitch.IsOn)
        {
            return;
        }

        TestContext.Progress.WriteLine($"Compiled functions: {CompilationSwitch.CompiledFunctions}");
        if (Environment.GetEnvironmentVariable("JINT_COMPILED_FUNCTIONS") is { Length: > 0 } floor)
        {
            Assert.That(CompilationSwitch.CompiledFunctions, Is.GreaterThanOrEqualTo(int.Parse(floor, CultureInfo.InvariantCulture)));
        }
    }
}
