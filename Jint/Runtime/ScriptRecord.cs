namespace Jint.Runtime;

internal sealed record ScriptRecord(
    Realm Realm,
    Script EcmaScriptCode,
    string? Location,
    ParsingConstraints ParsingConstraints,
    ParserOptions? ParserOptions,
    string? BaseUrl = null) : IScriptOrModule
{
    string? IScriptOrModule.BaseLocation => BaseUrl ?? Location;

    Program IScriptOrModule.Program => EcmaScriptCode;
}
