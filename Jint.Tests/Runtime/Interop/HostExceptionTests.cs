#if NET8_0_OR_GREATER
#nullable enable

using System.Reflection;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime.Interop;

public class HostExceptionTests
{
    private static readonly Type[] _types =
    [
        typeof(bool), typeof(char), typeof(sbyte), typeof(byte), typeof(short), typeof(ushort), typeof(int), typeof(uint),
        typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal), typeof(IntPtr), typeof(UIntPtr),
        typeof(DateTime), typeof(OfSByte), typeof(OfUInt16), typeof(OfInt32), typeof(DayOfWeek), typeof(OfUInt64),
    ];

    private static readonly Type[] _parameterTypes =
        [.. _types, typeof(int?), typeof(long?), typeof(DayOfWeek?), typeof(object), typeof(string), typeof(int[]), typeof(IConvertible)];

    private static readonly object?[] _arguments =
        [.. _types.Select(Activator.CreateInstance), null, Type.Missing, "text", new object(), new int[1], new uint[1]];

    /// <summary>
    /// Reflection throws an <see cref="ArgumentException"/> for arguments that it refuses, and the member can throw one
    /// itself. Only the second one is an exception of the host, in a <see cref="TargetInvocationException"/>.
    /// </summary>
    [Theory]
    [InlineData(nameof(ByValue))]
    [InlineData(nameof(ByReference))]
    [InlineData(nameof(WithDefaultValue))]
    public void ARefusalOfReflectionIsToldFromAnArgumentExceptionOfTheMember(string name)
    {
        var engine = new Engine();
        var definition = typeof(HostExceptionTests).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;
        var wrong = new List<string>();
        foreach (var type in _parameterTypes)
        {
            var method = definition.MakeGenericMethod(type);
            foreach (var argument in _arguments)
            {
                _called = false;
                var exception = Record.Exception(() => HostException.Invoke(engine, method, target: null, [argument]));
                if (exception is not (ArgumentException or TargetInvocationException { InnerException: ArgumentException })
                    || exception is TargetInvocationException != _called)
                {
                    wrong.Add($"{argument ?? "null"} ({argument?.GetType()}) for {type}: {exception?.GetType()}, called: {_called}");
                }
            }
        }

        wrong.Should().BeEmpty();
    }

    [ThreadStatic]
    private static bool _called;

    private static void ByValue<T>(T _) => Fail();
    private static void ByReference<T>(ref T _) => Fail();
    private static void WithDefaultValue<T>(T _ = default!) => Fail();

    private static void Fail()
    {
        _called = true;
        throw new ArgumentException("of the member");
    }

    private enum OfSByte : sbyte;

    private enum OfUInt16 : ushort;

    private enum OfInt32;

    private enum OfUInt64 : ulong;
}
#endif
