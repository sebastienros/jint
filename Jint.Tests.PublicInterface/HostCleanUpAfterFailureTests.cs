#nullable enable

using System.Globalization;
using System.IO;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.Runtime.Modules;
using Module = Jint.Runtime.Modules.Module;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Code of the host fails, and its clean-up runs into a limit and recovers from that. The engine goes on with the failure and
/// not with the limit, although the filter of its handler has seen both.
/// </summary>
public class HostCleanUpAfterFailureTests
{
    private const string Failure = "failure of the host";

    [Fact]
    public void AnImportThatTheHostStartsFailsWithTheFailure()
    {
        var engine = CreateEngine(new Loader(failsToResolve: true));

        var operation = engine.Modules.StartImport("module");
        engine.Advanced.ProcessTasks();

        operation.IsFaulted.Should().BeTrue();
        operation.Error!.AsObject().Get("message").AsString().Should().Be(Failure);
    }

    [Theory]
    [InlineData("resolving")]
    [InlineData("loading")]
    [InlineData("module source")]
    public void AnImportInAJobFailsWithTheFailure(string part)
    {
        var engine = CreateEngine(part == "module source" ? new SourceLoader() : new Loader(failsToResolve: part == "resolving"));

        engine.Execute("""
            var message = 'none';
            Promise.resolve().then(() => import('module')).catch(e => { message = e.message; });
            """);
        engine.Advanced.ProcessTasks();

        engine.Evaluate("message").AsString().Should().Be(Failure);
    }

    [Fact]
    public void AConversionFailsWithTheFailure()
    {
        var converter = new DefaultTypeConverter(new Engine());

        var exception = Record.Exception(() => converter.Convert(new FailingNumber(), typeof(int), CultureInfo.InvariantCulture));

        exception.Should().BeOfType<IOException>().Which.Message.Should().Be(Failure);
    }

    private static Engine CreateEngine(IModuleLoader loader) => new(options => options.EnableModules(loader));

    private static T Fail<T>()
    {
        try
        {
            throw new IOException(Failure);
        }
        finally
        {
            CleanUp();
        }
    }

    private static void CleanUp()
    {
        try
        {
            try
            {
                throw new ExecutionCanceledException();
            }
            finally
            {
                // Takes the place of the limit, which has passed every filter above by now.
                throw new InvalidDataException("failure of the clean-up");
            }
        }
        catch (InvalidDataException)
        {
        }
    }

    private sealed class Loader(bool failsToResolve) : IAsyncModuleLoader
    {
        public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => failsToResolve
                ? Fail<ResolvedSpecifier>()
                : new ResolvedSpecifier(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.Bare);

        public Module LoadModule(Engine engine, ResolvedSpecifier resolved) => throw new NotSupportedException();

        public void LoadModuleAsync(Engine engine, ResolvedSpecifier resolved, ModuleLoadCompletion completion) => Fail<bool>();
    }

    private sealed class SourceLoader : AsyncModuleLoader
    {
        public override ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.Bare);

        protected override Task<string> LoadModuleContentsAsync(Engine engine, ResolvedSpecifier resolved, CancellationToken cancellationToken)
            => Task.FromResult("export default 1;");

        protected override ObjectInstance? GetModuleSource(Engine engine, ResolvedSpecifier resolved) => Fail<ObjectInstance>();
    }

    private sealed class FailingNumber : IConvertible
    {
        public TypeCode GetTypeCode() => TypeCode.Object;

        public bool ToBoolean(IFormatProvider? provider) => Fail<bool>();

        public byte ToByte(IFormatProvider? provider) => Fail<byte>();

        public char ToChar(IFormatProvider? provider) => Fail<char>();

        public DateTime ToDateTime(IFormatProvider? provider) => Fail<DateTime>();

        public decimal ToDecimal(IFormatProvider? provider) => Fail<decimal>();

        public double ToDouble(IFormatProvider? provider) => Fail<double>();

        public short ToInt16(IFormatProvider? provider) => Fail<short>();

        public int ToInt32(IFormatProvider? provider) => Fail<int>();

        public long ToInt64(IFormatProvider? provider) => Fail<long>();

        public sbyte ToSByte(IFormatProvider? provider) => Fail<sbyte>();

        public float ToSingle(IFormatProvider? provider) => Fail<float>();

        public string ToString(IFormatProvider? provider) => Fail<string>();

        public object ToType(Type conversionType, IFormatProvider? provider) => Fail<object>();

        public ushort ToUInt16(IFormatProvider? provider) => Fail<ushort>();

        public uint ToUInt32(IFormatProvider? provider) => Fail<uint>();

        public ulong ToUInt64(IFormatProvider? provider) => Fail<ulong>();
    }
}
