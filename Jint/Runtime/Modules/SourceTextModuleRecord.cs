using System.Diagnostics;
using Jint.Native;
using Jint.Native.AsyncFunction;
using Jint.Native.Disposable;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter;

namespace Jint.Runtime.Modules;

/// <summary>
/// The alternatives an ImportEntry's or an ExportEntry's [[ImportName]] may take beyond an ordinary
/// String: namespace-object for an ImportEntry (https://tc39.es/ecma262/#importentry-record), all and
/// all-but-default for an ExportEntry (https://tc39.es/ecma262/#exportentry-record).
/// <para>
/// They are a separate discriminator rather than reserved strings because a ModuleExportName has been
/// an arbitrary StringLiteral since ES2022 (https://tc39.es/ecma262/#prod-ModuleExportName) --
/// <c>export { x as "*" }</c> and <c>import { "*" as y } from "..."</c> are ordinary syntax, so any
/// string picked as a marker is a name that some module may genuinely import or export.
/// </para>
/// </summary>
internal enum ModuleImportName
{
    /// <summary>[[ImportName]] is the String carried alongside this discriminator.</summary>
    Name,

    /// <summary>
    /// namespace-object / all / all-but-default: the requested module's namespace object, from
    /// <c>import * as ns from "m"</c>, <c>export * as ns from "m"</c> and <c>export * from "m"</c>.
    /// An ExportEntry tells the last two apart by its [[ExportName]] being null, exactly as
    /// ParseModule (https://tc39.es/ecma262/#sec-parsemodule) does.
    /// </summary>
    Namespace,

    /// <summary>
    /// A re-export of a source-phase import (https://tc39.es/proposal-source-phase-imports/):
    /// the requested module's [[ModuleSource]] rather than any of its exports.
    /// </summary>
    ModuleSource,
}

/// <summary>
/// https://tc39.es/ecma262/#importentry-record
/// </summary>
internal sealed record ImportEntry(ModuleRequest ModuleRequest, string? ImportName, string LocalName, ModuleImportPhase Phase = ModuleImportPhase.Evaluation, ModuleImportName ImportNameKind = ModuleImportName.Name);

/// <summary>
/// https://tc39.es/ecma262/#exportentry-record
/// </summary>
internal sealed record ExportEntry(string? ExportName, ModuleRequest? ModuleRequest, string? ImportName, string? LocalName, ModuleImportName ImportNameKind = ModuleImportName.Name);

/// <summary>
/// https://tc39.es/ecma262/#sec-source-text-module-records
/// </summary>
internal class SourceTextModuleRecord : CyclicModuleRecord
{
    internal readonly Module _source;
    private readonly ParserOptions _parserOptions;
    private readonly ParsingConstraints _parsingConstraints;
    internal override ParsingConstraints ParsingConstraints => _parsingConstraints;
    internal override ParserOptions ParserOptions => _parserOptions;
    internal override Module Source => _source;
    private ExecutionContext _context;
    private ObjectInstance? _importMeta;
    private readonly List<ImportEntry>? _importEntries;
    internal readonly List<ExportEntry> _localExportEntries;

    /// <summary>
    /// The bound name of an <c>export default</c> of an expression, or of a class or function without a name.
    /// https://tc39.es/ecma262/#sec-static-semantics-boundnames
    /// </summary>
    internal const string DefaultBindingName = "*default*";
    private readonly List<ExportEntry> _indirectExportEntries;
    private readonly List<ExportEntry> _starExportEntries;

    // For TLA (Top-Level Await) support
    private JintStatementList? _tlaStatementList;
    private AsyncFunctionInstance? _tlaAsyncInstance;

    internal SourceTextModuleRecord(Engine engine, Realm realm, in Prepared<Module> source, string? location, bool isAsync)
        : base(engine, realm, location, isAsync)
    {
        Debug.Assert(source.IsValid);
        _source = source.Program!;
        _parserOptions = source.ParserOptions!;
        _parsingConstraints = engine.CombineParsingConstraints(source.ParsingConstraints);

        // https://tc39.es/ecma262/#sec-parsemodule

        HoistingScope.GetImportsAndExports(
            _source,
            out _requestedModules,
            out _importEntries,
            out _localExportEntries,
            out _indirectExportEntries,
            out _starExportEntries);

        //ToDo async modules
    }

    internal ObjectInstance? ImportMeta
    {
        get => _importMeta;
        set => _importMeta = value;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getexportednames
    /// </summary>
    public override List<string?> GetExportedNames(List<CyclicModuleRecord>? exportStarSet = null)
    {
        exportStarSet ??= new List<CyclicModuleRecord>();
        if (exportStarSet.Contains(this))
        {
            //Reached the starting point of an export * circularity
            return new List<string?>();
        }

        exportStarSet.Add(this);
        var exportedNames = new List<string?>();
        for (var i = 0; i < _localExportEntries.Count; i++)
        {
            var e = _localExportEntries[i];
            exportedNames.Add(e.ExportName);
        }

        for (var i = 0; i < _indirectExportEntries.Count; i++)
        {
            var e = _indirectExportEntries[i];
            exportedNames.Add(e.ExportName);
        }

        for (var i = 0; i < _starExportEntries.Count; i++)
        {
            var e = _starExportEntries[i];
            var requestedModule = _engine._host.GetImportedModule(this, e.ModuleRequest!.Value);
            var starNames = requestedModule.GetExportedNames(exportStarSet);

            for (var j = 0; j < starNames.Count; j++)
            {
                var n = starNames[j];
                if (!"default".Equals(n, StringComparison.Ordinal) && !exportedNames.Contains(n))
                {
                    exportedNames.Add(n);
                }
            }
        }

        return exportedNames;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-resolveexport
    /// </summary>
    internal override ResolvedBinding? ResolveExport(string? exportName, List<ExportResolveSetItem>? resolveSet = null)
    {
        resolveSet ??= new List<ExportResolveSetItem>();

        for (var i = 0; i < resolveSet.Count; i++)
        {
            var r = resolveSet[i];
            if (ReferenceEquals(this, r.Module) && string.Equals(exportName, r.ExportName, StringComparison.Ordinal))
            {
                // circular import request
                return null;
            }
        }

        resolveSet.Add(new ExportResolveSetItem(this, exportName));
        for (var i = 0; i < _localExportEntries.Count; i++)
        {
            var e = _localExportEntries[i];
            if (string.Equals(exportName, e.ExportName, StringComparison.Ordinal))
            {
                // i. Assert: module provides the direct binding for this export.
                return new ResolvedBinding(this, e.LocalName);
            }
        }

        for (var i = 0; i < _indirectExportEntries.Count; i++)
        {
            var e = _indirectExportEntries[i];
            if (string.Equals(exportName, e.ExportName, StringComparison.Ordinal))
            {
                var importedModule = _engine._host.GetImportedModule(this, e.ModuleRequest!.Value);
                if (e.ImportNameKind == ModuleImportName.ModuleSource)
                {
                    // Re-export of a source-phase import (import source x from "..."; export { x };).
                    return new ResolvedBinding(importedModule, "*source*");
                }
                else if (e.ImportNameKind == ModuleImportName.Namespace)
                {
                    // 1. Assert: module does not provide the direct binding for this export.
                    return new ResolvedBinding(importedModule, "*namespace*");
                }
                else
                {
                    // 1. Assert: module imports a specific binding for this export.
                    return importedModule.ResolveExport(e.ImportName, resolveSet);
                }
            }
        }

        if ("default".Equals(exportName, StringComparison.Ordinal))
        {
            // Assert: A default export was not explicitly defined by this module
            return null;
        }

        ResolvedBinding? starResolution = null;

        for (var i = 0; i < _starExportEntries.Count; i++)
        {
            var e = _starExportEntries[i];
            var importedModule = _engine._host.GetImportedModule(this, e.ModuleRequest!.Value);
            var resolution = importedModule.ResolveExport(exportName, resolveSet);
            if (resolution == ResolvedBinding.Ambiguous)
            {
                return resolution;
            }

            if (resolution is not null)
            {
                if (starResolution is null)
                {
                    starResolution = resolution;
                }
                else
                {
                    if (resolution.Module != starResolution.Module || !string.Equals(resolution.BindingName, starResolution.BindingName, StringComparison.Ordinal))
                    {
                        return ResolvedBinding.Ambiguous;
                    }
                }
            }
        }

        return starResolution;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-source-text-module-record-initialize-environment
    /// </summary>
    protected override void InitializeEnvironment()
    {
        for (var i = 0; i < _indirectExportEntries.Count; i++)
        {
            var e = _indirectExportEntries[i];
            var resolution = ResolveExport(e.ExportName);
            if (resolution is null || resolution == ResolvedBinding.Ambiguous)
            {
                Throw.SyntaxError(_realm, "Ambiguous import statement for identifier: " + e.ExportName);
            }
        }

        var realm = _realm;
        var env = JintEnvironment.NewModuleEnvironment(_engine, realm.GlobalEnv);
        _environment = env;

        // Left by an evaluation that was abandoned, when the module starts over.
        _importMeta = null;
        _tlaStatementList = null;
        _tlaAsyncInstance = null;

        if (_importEntries != null)
        {
            for (var i = 0; i < _importEntries.Count; i++)
            {
                var ie = _importEntries[i];

                var importedModule = _engine._host.GetImportedModule(this, ie.ModuleRequest);

                if (ie.Phase == ModuleImportPhase.Source)
                {
                    // import source x from "module" - bind x to the imported module's [[ModuleSource]].
                    var source = importedModule.ModuleSource;
                    if (source is null)
                    {
                        // Step 7.c.ii of
                        // https://tc39.es/proposal-source-phase-imports/#sec-source-text-module-record-initialize-environment:
                        // "If moduleSourceObject is empty, throw a SyntaxError exception." Empty is the case for
                        // every ECMA-262 module record, an ordinary JavaScript module included.
                        Throw.SyntaxError(_realm, "Source phase import is not supported for this module");
                    }

                    env.CreateImmutableBinding(ie.LocalName, strict: true);
                    env.InitializeBinding(ie.LocalName, source, DisposeHint.Normal);
                }
                else if (ie.Phase == ModuleImportPhase.Defer)
                {
                    // import defer * as ns from "module" - create deferred namespace
                    var ns = GetModuleNamespace(importedModule, ModuleImportPhase.Defer);
                    env.CreateImmutableBinding(ie.LocalName, strict: true);
                    env.InitializeBinding(ie.LocalName, ns, DisposeHint.Normal);
                }
                else if (ie.ImportNameKind == ModuleImportName.Namespace)
                {
                    var ns = GetModuleNamespace(importedModule);
                    env.CreateImmutableBinding(ie.LocalName, strict: true);
                    env.InitializeBinding(ie.LocalName, ns, DisposeHint.Normal);
                }
                else
                {
                    var resolution = importedModule.ResolveExport(ie.ImportName);
                    if (resolution is null || resolution == ResolvedBinding.Ambiguous)
                    {
                        Throw.SyntaxError(_realm, "Ambiguous import statement for identifier " + ie.ImportName);
                    }

                    if (string.Equals(resolution.BindingName, "*source*", StringComparison.Ordinal))
                    {
                        // Named import of a re-exported source-phase binding: bind to the [[ModuleSource]].
                        var source = resolution.Module.ModuleSource;
                        if (source is null)
                        {
                            Throw.SyntaxError(_realm, "Re-exported source binding has no module source");
                        }

                        env.CreateImmutableBinding(ie.LocalName, strict: true);
                        env.InitializeBinding(ie.LocalName, source, DisposeHint.Normal);
                    }
                    else if (string.Equals(resolution.BindingName, "*namespace*", StringComparison.Ordinal))
                    {
                        var ns = GetModuleNamespace(resolution.Module);
                        env.CreateImmutableBinding(ie.LocalName, strict: true);
                        env.InitializeBinding(ie.LocalName, ns, DisposeHint.Normal);
                    }
                    else
                    {
                        env.CreateImportBinding(ie.LocalName, resolution.Module, resolution.BindingName);
                    }
                }
            }
        }

        // Module code is always strict.
        var moduleContext = new ExecutionContext(this, _environment, _environment, null, realm, null, strict: true);
        _context = moduleContext;

        _engine.EnterExecutionContext(in _context);

        var hoistingScope = HoistingScope.GetModuleLevelDeclarations(_source, collectVarNames: true, collectLexicalNames: true);
        var hasDefaultBinding = _localExportEntries.Exists(static x => string.Equals(x.LocalName, DefaultBindingName, StringComparison.Ordinal));
        env.AllocateSlots(hoistingScope, hasDefaultBinding);
        if (hasDefaultBinding)
        {
            env.CreateMutableBinding(DefaultBindingName);
        }

        var varDeclarations = hoistingScope._variablesDeclarations;
        var declaredVarNames = new HashSet<Key>();
        if (varDeclarations != null)
        {
            var boundNames = new List<Key>();
            for (var i = 0; i < varDeclarations.Count; i++)
            {
                var d = varDeclarations[i];
                boundNames.Clear();
                d.GetBoundNames(boundNames);
                for (var j = 0; j < boundNames.Count; j++)
                {
                    var dn = boundNames[j];
                    if (declaredVarNames.Add(dn))
                    {
                        env.CreateMutableBinding(dn);
                        env.InitializeBinding(dn, Undefined, d.Kind.GetDisposeHint());
                    }
                }
            }
        }

        if (hoistingScope._lexicalDeclarations != null)
        {
            var cache = DeclarationCacheBuilder.Build(hoistingScope._lexicalDeclarations);
            for (var i = 0; i < cache.Declarations.Count; i++)
            {
                var declaration = cache.Declarations[i];
                foreach (var bn in declaration.BoundNames)
                {
                    if (declaration.IsConstantDeclaration)
                    {
                        env.CreateImmutableBinding(bn);
                    }
                    else
                    {
                        env.CreateMutableBinding(bn);
                    }
                }
            }
        }

        var functionDeclarations = hoistingScope._functionDeclarations;

        if (functionDeclarations != null)
        {
            for (var i = 0; i < functionDeclarations.Count; i++)
            {
                var d = functionDeclarations[i];
                var fn = d.Id?.Name ?? DefaultBindingName;
                var fd = new JintFunctionDefinition(d);
                var fo = realm.Intrinsics.Function.InstantiateFunctionObject(fd, env, privateEnv: null);
                if (d.Id is null)
                {
                    // its binding exists already
                    fo.SetFunctionName("default");
                }
                else
                {
                    env.CreateMutableBinding(fn, canBeDeleted: true);
                }

                env.InitializeBinding(fn, fo, DisposeHint.Normal);
            }
        }

        _engine.LeaveExecutionContext();
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-source-text-module-record-execute-module
    /// </summary>
    internal override Completion ExecuteModule(PromiseCapability? capability = null)
    {
        // Module code is always strict; the moduleContext carries strict:true, replacing the
        // former StrictModeScope(strict: true, force: true).
        var moduleContext = new ExecutionContext(
            this,
            _environment,
            _environment,
            privateEnvironment: null,
            _realm,
            parserOptions: _parserOptions,
            strict: true);
        if (!_hasTLA)
        {
            var result = Completion.Empty();
            _engine.EnterExecutionContext(in moduleContext);
            try
            {
                var statementList = new JintStatementList(statement: null, _source.Body);

                //Create new evaluation context when called from e.g. module tests
                var context = _engine._evaluationContext;

                result = statementList.Execute(context);
            }
            finally
            {
                try
                {
                    result = _environment.DisposeResources(result);
                }
                finally
                {
                    _engine.LeaveExecutionContext();
                }
            }

            return result;
        }
        else
        {
            // https://tc39.es/ecma262/#sec-source-text-module-record-execute-module
            // Top-Level Await: execute module asynchronously. Module code is always strict; the
            // moduleContext (and the async context derived from it) carries strict:true.
            _engine.EnterExecutionContext(in moduleContext);

            // Create the statement list and async instance once, reuse for resumption
            if (_tlaStatementList is null)
            {
                // Engines that share a prepared module share its tree: the first one marks it, and the lock holds back
                // the others until it has. A module with top-level await always ends up with a mark of its own.
                lock (_source)
                {
                    if (!SuspensionPoints.MaySuspend(_source))
                    {
                        SuspensionPoints.MarkBody(_source, asyncGenerator: false);
                    }
                }

                _tlaStatementList = new JintStatementList(statement: null, _source.Body);
                _tlaAsyncInstance = new AsyncFunctionInstance
                {
                    _state = AsyncFunctionState.Executing,
                    _capability = capability!,
                    _body = _tlaStatementList
                };
            }
            else
            {
                // Update capability for this execution (may differ between calls)
                _tlaAsyncInstance!._capability = capability!;
                _tlaAsyncInstance._state = AsyncFunctionState.Executing;
            }

            // Update the execution context with the async function instance
            var asyncContext = _engine.ExecutionContext.UpdateAsyncFunction(_tlaAsyncInstance);
            _tlaAsyncInstance._savedContext = asyncContext;

            // Replace the current execution context with the updated one
            _engine.LeaveExecutionContext();
            _engine.EnterExecutionContext(in asyncContext);

            // Create evaluation context
            var context = _engine._evaluationContext;

            Completion result;
            Exception? interruption = null;
            Exception? thrown = null;
            try
            {
                result = _tlaStatementList.Execute(context);
                interruption = null;
            }
            catch (Exception e) when (ThrowCompletion.Is(e, out interruption, ref thrown))
            {
                interruption = null;
                var error = ThrowCompletion.ValueOf(thrown, _realm);

                // Leave the module's execution context up front so the dispose chain's
                // Promise.then callbacks don't run with it still on the stack — same
                // rationale as the AsyncGenerator path (see AsyncGeneratorInstance).
                var env = _environment;
                _engine.LeaveExecutionContext();
                _tlaAsyncInstance!._state = AsyncFunctionState.Completed;
                var cap = capability!;
                if (!env.HasDisposeResources)
                {
                    cap.Reject(error);
                }
                else
                {
                    DisposeResourcesHelper.DisposeAndThen(
                        _engine,
                        _realm,
                        env,
                        new Completion(CompletionType.Throw, error, null!),
                        final => cap.Reject(final.Value),
                        EndInterruptedEvaluation,
                        cap);
                }
                return new Completion(CompletionType.Normal, JsValue.Undefined, null!);
            }
            finally
            {
                if (interruption is not null)
                {
                    // a raw constraint exception (TimeoutException, ExecutionCanceledException) must
                    // not leak the entered frame: the execution-context depth gates the host-boundary
                    // constraint checks, and a leaked frame would satisfy the gate forever
                    _engine.LeaveExecutionContext();
                }
            }

            // Check if we suspended at an await
            if (_tlaAsyncInstance._state == AsyncFunctionState.SuspendedAwait)
            {
                // Suspended - promise reaction will resume execution later
                // Leave context to restore caller's context (will re-enter on resume)
                _engine.LeaveExecutionContext();
                return new Completion(CompletionType.Normal, JsValue.Undefined, null!);
            }

            // Module body complete. Leave context BEFORE dispatching the dispose chain
            // so its Promise.then callbacks run with the caller's context on top, not
            // the module's — otherwise a later sync await would mis-route via this
            // module's _tlaAsyncInstance.
            {
                var env = _environment;
                _engine.LeaveExecutionContext();
                _tlaAsyncInstance._state = AsyncFunctionState.Completed;
                var cap = capability!;
                if (!env.HasDisposeResources)
                {
                    SettleTla(cap, result);
                }
                else
                {
                    DisposeResourcesHelper.DisposeAndThen(_engine, _realm, env, result,
                        final => SettleTla(cap, final),
                        EndInterruptedEvaluation,
                        cap);
                }
            }

            return new Completion(CompletionType.Normal, JsValue.Undefined, null!);
        }
    }

    /// <summary>
    /// Whether <paramref name="instance"/> runs the body of this module, and not an async function in it.
    /// </summary>
    internal bool HasBody(AsyncFunctionInstance instance) => ReferenceEquals(_tlaAsyncInstance, instance);

    private static void SettleTla(PromiseCapability capability, Completion final)
    {
        if (final.Type == CompletionType.Normal)
        {
            capability.Resolve(JsValue.Undefined);
        }
        else if (final.Type == CompletionType.Throw)
        {
            capability.Reject(final.Value);
        }
        else
        {
            capability.Resolve(final.Value);
        }
    }
}
