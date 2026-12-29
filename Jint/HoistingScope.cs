using Jint.Runtime.Interpreter;
using Jint.Runtime.Modules;

namespace Jint;

internal sealed class HoistingScope
{
    internal readonly List<FunctionDeclaration>? _functionDeclarations;

    internal readonly List<VariableDeclaration>? _variablesDeclarations;
    internal readonly List<Key>? _varNames;

    internal readonly List<Declaration>? _lexicalDeclarations;
    internal readonly List<Key>? _lexicalNames;

    /// <summary>
    /// B.3.2/B.3.3: Block-level function declarations that need AnnexB var hoisting in sloppy mode.
    /// </summary>
    internal readonly List<FunctionDeclaration>? _annexBFunctionDeclarations;

    /// <summary>
    /// Whether some path through the tree is deeper than the fixed limit allowed when it counted chains too; see
    /// <see cref="SyntaxNesting"/>.
    /// </summary>
    internal readonly bool _beyondFixedLimit;

    private HoistingScope(
        bool beyondFixedLimit,
        List<FunctionDeclaration>? functionDeclarations,
        List<Key>? varNames,
        List<VariableDeclaration>? variableDeclarations,
        List<Declaration>? lexicalDeclarations,
        List<Key>? lexicalNames,
        List<FunctionDeclaration>? annexBFunctionDeclarations = null)
    {
        _beyondFixedLimit = beyondFixedLimit;
        _functionDeclarations = functionDeclarations;
        _varNames = varNames;
        _variablesDeclarations = variableDeclarations;
        _lexicalDeclarations = lexicalDeclarations;
        _lexicalNames = lexicalNames;
        _annexBFunctionDeclarations = annexBFunctionDeclarations;
    }

    public static HoistingScope GetProgramLevelDeclarations(
        Program script,
        bool collectVarNames = false,
        bool collectLexicalNames = false)
    {
        // A module root is a Program too, so the flag has to be derived from the node rather than defaulted -
        // otherwise the same AST answers differently depending on which factory was called, and the module's
        // own exported lexical declarations go missing from the scope this returns.
        var treeWalker = new ScriptWalker(collectVarNames, collectLexicalNames, module: script is AstModule);
        treeWalker.Walk(script);

        return new HoistingScope(
            treeWalker._beyondFixedLimit,
            treeWalker._functions,
            treeWalker._varNames,
            treeWalker._variableDeclarations,
            treeWalker._lexicalDeclarations,
            treeWalker._lexicalNames,
            treeWalker._annexBFunctions);
    }

    public static HoistingScope GetFunctionLevelDeclarations(bool strict, IFunction node)
    {
        // A function body is never module scope, whatever encloses it: an export declaration cannot appear inside one.
        var treeWalker = new ScriptWalker(collectVarNames: true, collectLexicalNames: true, module: false);
        treeWalker.Walk(node.Body);

        return new HoistingScope(
            treeWalker._beyondFixedLimit,
            treeWalker._functions,
            treeWalker._varNames,
            treeWalker._variableDeclarations,
            treeWalker._lexicalDeclarations,
            treeWalker._lexicalNames,
            strict ? null : treeWalker._annexBFunctions);
    }

    public static HoistingScope GetModuleLevelDeclarations(
        AstModule module,
        bool collectVarNames = false,
        bool collectLexicalNames = false)
    {
        // modules area always strict
        var treeWalker = new ScriptWalker(collectVarNames, collectLexicalNames, module: true);
        treeWalker.Walk(module);
        return new HoistingScope(
            treeWalker._beyondFixedLimit,
            treeWalker._functions,
            treeWalker._varNames,
            treeWalker._variableDeclarations,
            treeWalker._lexicalDeclarations,
            treeWalker._lexicalNames);
    }

    public static void GetImportsAndExports(
        AstModule module,
        out HashSet<ModuleRequest> requestedModules,
        out List<ImportEntry>? importEntries,
        out List<ExportEntry> localExportEntries,
        out List<ExportEntry> indirectExportEntries,
        out List<ExportEntry> starExportEntries)
    {
        var treeWalker = new ModuleWalker();
        treeWalker.Visit(module);

        importEntries = treeWalker._importEntries;
        requestedModules = treeWalker._requestedModules ?? [];
        var importedBoundNames = new HashSet<string?>(StringComparer.Ordinal);

        if (importEntries != null)
        {
            for (var i = 0; i < importEntries.Count; i++)
            {
                var ie = importEntries[i];

                if (ie.LocalName is not null)
                {
                    importedBoundNames.Add(ie.LocalName);
                }
            }
        }

        var exportEntries = treeWalker._exportEntries;
        localExportEntries = [];
        indirectExportEntries = [];
        starExportEntries = [];

        if (exportEntries != null)
        {
            for (var i = 0; i < exportEntries.Count; i++)
            {
                var ee = exportEntries[i];

                if (ee.ModuleRequest is null)
                {
                    if (!importedBoundNames.Contains(ee.LocalName))
                    {
                        localExportEntries.Add(ee);
                    }
                    else
                    {
                        for (var j = 0; j < importEntries!.Count; j++)
                        {
                            var ie = importEntries[j];
                            if (string.Equals(ie.LocalName, ee.LocalName, StringComparison.Ordinal))
                            {
                                if (ie.Phase == ModuleImportPhase.Source)
                                {
                                    // Re-export of a source-phase import (import source x from "..."; export { x };).
                                    // ParseModule reclassifies this as an indirect export whose ImportName is ~source~.
                                    indirectExportEntries.Add(new(ee.ExportName, ie.ModuleRequest, ImportName: null, LocalName: null, ModuleImportName.ModuleSource));
                                }
                                else if (ie.Phase == ModuleImportPhase.Defer)
                                {
                                    // Deferred namespace imports re-exported should be treated as local exports
                                    // so the deferred namespace object is returned from the environment binding
                                    localExportEntries.Add(ee);
                                }
                                else if (ie.ImportNameKind == ModuleImportName.Namespace)
                                {
                                    // Per ECMAScript 16.2.1.7.1 step 10.b.ii:
                                    // This is a re-export of an imported module namespace object.
                                    // Create an indirect export entry with [[ImportName]]: all.
                                    indirectExportEntries.Add(new(ee.ExportName, ie.ModuleRequest, ImportName: null, LocalName: null, ModuleImportName.Namespace));
                                }
                                else
                                {
                                    indirectExportEntries.Add(new(ee.ExportName, ie.ModuleRequest, ie.ImportName, null));
                                }

                                break;
                            }
                        }
                    }
                }
                else if (ee.ImportNameKind == ModuleImportName.Namespace && ee.ExportName is null)
                {
                    starExportEntries.Add(ee);
                }
                else
                {
                    indirectExportEntries.Add(ee);
                }
            }
        }
    }

    private sealed class ScriptWalker
    {
        internal List<FunctionDeclaration>? _functions;

        private readonly bool _collectVarNames;
        internal List<VariableDeclaration>? _variableDeclarations;
        internal List<Key>? _varNames;

        private readonly bool _collectLexicalNames;
        internal List<Declaration>? _lexicalDeclarations;
        internal List<Key>? _lexicalNames;

        /// <summary>
        /// Whether the walk started at an <see cref="AstModule"/>. Only there can an export declaration wrap a
        /// module-level lexical declaration, so a script or function body walk stops at the root test. It has no
        /// default: every entry point must state it, because getting it wrong silently drops declarations.
        /// </summary>
        private readonly bool _module;

        /// <summary>
        /// B.3.2/B.3.3: Function declarations inside blocks/switch cases in sloppy mode.
        /// </summary>
        internal List<FunctionDeclaration>? _annexBFunctions;

        /// <summary>
        /// How many walk frames are live, and the stack the walk may still spend: the stack probe's gate. Not
        /// restored when a walk throws, since the walker is abandoned with the exception. Fields of the walker rather
        /// than <see cref="SyntaxNesting"/>'s thread-static state, because the walker lives exactly as long as one walk.
        /// </summary>
        private int _depth;
        private SyntaxNesting.StackBudget _budget;

        /// <summary>
        /// Whether some path has gone past the levels the fixed limit allowed when it counted chains too.
        /// </summary>
        internal bool _beyondFixedLimit;

        public ScriptWalker(bool collectVarNames, bool collectLexicalNames, bool module)
        {
            _collectVarNames = collectVarNames;
            _collectLexicalNames = collectLexicalNames;
            _module = module;
        }

        /// <summary>
        /// Walks a script, module or function body. A concise arrow's body is an expression, which declares
        /// nothing and is only measured.
        /// </summary>
        public void Walk(Node root)
        {
            if (root is Expression expression)
            {
                VisitExpression(expression, SyntaxNesting.Unprobed.Root);
            }
            else
            {
                Visit(root, null, SyntaxNesting.Unprobed.Root);
            }

            if (_beyondFixedLimit)
            {
                SyntaxNesting.MarkBeyondFixedLimit(root);
            }
        }

        // labelHost / labelHostParent: when `node` is a LabelledStatement, the statement-list container
        // the label chain sits in and that container's own parent. A LabelledStatement is transparent
        // for the FunctionDeclaration classification below - TopLevelVarScopedDeclarations sees through
        // the label (so `l: function f(){}` at the top level of a script or function body hoists like
        // any other function declaration) while VarScopedDeclarations does not (so inside a Block it is
        // scoped to that Block).
        // The nesting is passed by reference, as is VisitCore's: a statement nested in another takes a frame of each.
        private void Visit(Node node, Node? parent, in SyntaxNesting.Unprobed entered, LexicalScope? enclosingScope = null, Node? labelHost = null, Node? labelHostParent = null)
        {
            var nesting = entered;
            EnterLevel(in nesting);

            // An `else if` is the `else`'s tail position, so a chain of them is walked in this loop rather than one
            // frame deeper per arm. Its arms share the scope the chain sits in: an `if` declares nothing of its own.
            while (VisitCore(node, parent, in nesting, enclosingScope, labelHost, labelHostParent) is { } elseIf)
            {
                parent = node;
                node = elseIf;
                nesting = nesting.ContinueChain();
                labelHost = null;
                labelHostParent = null;
                CheckFixedLimit(in nesting);
            }

            _depth--;
        }

        /// <summary>
        /// Bounds the walk, which is as deep as the tree: by the fixed limit for nesting no evaluation probe covers,
        /// and by the stack for the rest.
        /// </summary>
        private void EnterLevel(in SyntaxNesting.Unprobed nesting)
        {
            CheckFixedLimit(in nesting);
            if (++_depth > SyntaxNesting.UncheckedDepth && nesting.Level > SyntaxNesting.MaxUnprobedDepth && !_budget.HasHeadroom())
            {
                SyntaxNesting.ThrowTooDeep();
            }
        }

        private void CheckFixedLimit(in SyntaxNesting.Unprobed nesting)
        {
            if (nesting.Level > SyntaxNesting.MaxUnprobedDepth)
            {
                _beyondFixedLimit = true;
                if (nesting.Depth > SyntaxNesting.MaxUnprobedDepth)
                {
                    SyntaxNesting.ThrowExceedsMaximumDepth();
                }
            }
        }

        /// <summary>
        /// Measures an expression, which declares nothing in this scope: the function, arrow, method and static
        /// block inside one are var scopes of their own, walked when their definitions are built. An operator chain
        /// is followed down its left operands in a loop, since the parser builds one of any length.
        /// </summary>
        private void VisitExpression(Node node, SyntaxNesting.Unprobed nesting)
        {
            EnterLevel(in nesting);

            while (node is BinaryExpression binary)
            {
                var right = binary.Right;
                if (!right.ChildNodes.IsEmpty())
                {
                    VisitExpression(right, right is BinaryExpression ? nesting.ContinueChain() : nesting.Enter());
                }

                var left = binary.Left;
                if (left.ChildNodes.IsEmpty())
                {
                    _depth--;
                    return;
                }

                nesting = left is BinaryExpression ? nesting.ContinueChain() : nesting.Enter();
                CheckFixedLimit(in nesting);
                node = left;
            }

            foreach (var child in node.ChildNodes)
            {
                if (child.Type is not (NodeType.FunctionExpression or NodeType.ArrowFunctionExpression or NodeType.StaticBlock)
                    && !child.ChildNodes.IsEmpty())
                {
                    VisitExpression(child, nesting.Enter());
                }
            }

            _depth--;
        }

        /// <returns>The <c>else if</c> of an <c>if</c>, which the caller walks next in place of a recursion.</returns>
        private Node? VisitCore(Node node, Node? parent, in SyntaxNesting.Unprobed nesting, LexicalScope? enclosingScope, Node? labelHost = null, Node? labelHostParent = null)
        {
            Node? elseIf = null;
            // What the root declares is left out: the instantiation of the code asks for those names itself.
            var scope = parent is null ? null : LexicalScope.Enter(node, enclosingScope);

            // https://tc39.es/ecma262/#sec-module-semantics-static-semantics-lexicallyscopeddeclarations
            // Only a direct child of the module, or an export wrapping one, is a module item; a top-level block or `for` head is not.
            // Outside a module the module-item question cannot arise, so the root test is the whole answer.
            var atTopLevel = parent is null
                || (_module && node.Type is NodeType.ExportNamedDeclaration or NodeType.ExportDefaultDeclaration && parent is AstModule);

            foreach (var childNode in node.ChildNodes)
            {
                var childType = childNode.Type;
                if (childType == NodeType.VariableDeclaration)
                {
                    var variableDeclaration = (VariableDeclaration) childNode;
                    if (variableDeclaration.Kind == VariableDeclarationKind.Var)
                    {
                        _variableDeclarations ??= [];
                        _variableDeclarations.Add(variableDeclaration);
                        if (_collectVarNames)
                        {
                            _varNames ??= [];
                            ref readonly var nodeList = ref variableDeclaration.Declarations;
                            foreach (var declaration in nodeList)
                            {
                                declaration.Id.GetBoundNames(_varNames);
                            }
                        }
                    }

                    if (atTopLevel && variableDeclaration.Kind != VariableDeclarationKind.Var)
                    {
                        _lexicalDeclarations ??= [];
                        _lexicalDeclarations.Add(variableDeclaration);
                        if (_collectLexicalNames)
                        {
                            _lexicalNames ??= [];
                            ref readonly var nodeList = ref variableDeclaration.Declarations;
                            foreach (var declaration in nodeList)
                            {
                                declaration.Id.GetBoundNames(_lexicalNames);
                            }
                        }
                    }
                }
                else if (childType == NodeType.FunctionDeclaration)
                {
                    // Function declarations are regular hoisted functions unless they appear in
                    // block-level positions (blocks, switch cases, if statement clauses).
                    // Per B.3.2/B.3.3, block-level function declarations in sloppy mode get
                    // special AnnexB hoisting behavior.
                    // A LabelledStatement is transparent here (Annex B.3.1 legalizes the form and
                    // every web implementation gives it the same treatment as an unlabelled one):
                    // `l: function f(){}` hoists like any other declaration at the top level of a
                    // script or function body, and is a block-level declaration when it appears in a
                    // Block or CaseClause - see the labelHost parameter.
                    var host = labelHost ?? node;
                    var hostParent = labelHost is not null ? labelHostParent : parent;
                    if (hostParent is null || host.Type is not (NodeType.BlockStatement or NodeType.SwitchCase or NodeType.IfStatement))
                    {
                        _functions ??= [];
                        _functions.Add((FunctionDeclaration) childNode);
                    }
                    else
                    {
                        // B.3.2/B.3.3: Collect block-level function declarations for AnnexB hoisting
                        // Only regular function declarations get AnnexB treatment (not generators, async, or async generators),
                        // and only where a VariableStatement in their place would be no early error: not when a scope around
                        // their block declares the name. The block itself does not count: nothing else that it declares can
                        // have the name, except a second function. By the wording of B.3.2 neither of two such functions would
                        // be copied, because a VariableStatement in place of either is an early error beside the other. The
                        // engines copy both, and so does this. A function that is the body of an `if` is in a block of its own.
                        var funcDecl = (FunctionDeclaration) childNode;
                        var aroundBlock = host.Type == NodeType.IfStatement ? scope : scope!.Outer;
                        if (!funcDecl.Generator && !funcDecl.Async && aroundBlock?.Declares(funcDecl.Id!.Name) != true)
                        {
                            _annexBFunctions ??= [];
                            _annexBFunctions.Add(funcDecl);
                        }
                    }
                }
                else if (childType == NodeType.ClassDeclaration && atTopLevel)
                {
                    var classDeclaration = (ClassDeclaration) childNode;
                    _lexicalDeclarations ??= [];
                    _lexicalDeclarations.Add(classDeclaration);

                    // A class name is a lexically declared name of this scope just as a let/const one is, and
                    // B.3.2.1 skips the var-hoisting of a block-level function whose name is lexically declared.
                    // The Id is null for `export default class {}`, which binds *default* rather than a name.
                    if (_collectLexicalNames && classDeclaration.Id is not null)
                    {
                        _lexicalNames ??= [];
                        _lexicalNames.Add(classDeclaration.Id.Name);
                    }
                }

                // A function and a class static block are var scopes of their own (a static block is hoisted as a
                // function body by ClassStaticBlockDefinitionEvaluation), walked when their definitions are built,
                // so nothing they declare may reach this one.
                if (childType is NodeType.FunctionDeclaration or NodeType.FunctionExpression or NodeType.ArrowFunctionExpression or NodeType.StaticBlock
                    || childNode.ChildNodes.IsEmpty())
                {
                    continue;
                }

                // An expression contributes nothing to
                // https://tc39.es/ecma262/#sec-static-semantics-varscopeddeclarations or to the lexically scoped
                // declarations, so it is only measured.
                if (childNode is Expression)
                {
                    VisitExpression(childNode, nesting.Enter());
                    continue;
                }

                // An `else if` continues a chain that carries evaluation probes (JintStackProbeStatement), and is the
                // last child: the caller walks it next.
                if (childType == NodeType.IfStatement && node is IfStatement ifStatement && ReferenceEquals(ifStatement.Alternate, childNode))
                {
                    elseIf = childNode;
                    continue;
                }

                var childNesting = nesting.Enter();

                // Carry this statement list's container into a label chain so the classification
                // above can see through it (labels nest, so an already-set host wins).
                if (childType == NodeType.LabeledStatement)
                {
                    Visit(childNode, node, in childNesting, scope, labelHost ?? node, labelHost is not null ? labelHostParent : parent);
                }
                else
                {
                    Visit(childNode, node, in childNesting, scope);
                }
            }

            return elseIf;
        }
    }

    /// <summary>
    /// A scope inside the walked code that declares names lexically: a block, the block of a <c>switch</c>, the head of
    /// a loop, or a <c>catch</c> parameter that is a pattern. The names are collected when the first function in a block
    /// asks for them, since most code has none.
    /// </summary>
    private sealed class LexicalScope
    {
        private readonly Node _node;
        private HashSet<Key>? _names;

        private LexicalScope(Node node, LexicalScope? outer)
        {
            _node = node;
            Outer = outer;
        }

        internal LexicalScope? Outer { get; }

        /// <summary>
        /// The scope that the children of <paramref name="node"/> are in: <paramref name="outer"/>, unless the node opens
        /// one that declares something. A block with a function of its own always does.
        /// </summary>
        internal static LexicalScope? Enter(Node node, LexicalScope? outer)
        {
            var declares = node.Type switch
            {
                NodeType.BlockStatement => DeclaresAny(in ((BlockStatement) node).Body),
                NodeType.SwitchStatement => DeclaresAny((SwitchStatement) node),
                NodeType.ForStatement or NodeType.ForInStatement or NodeType.ForOfStatement
                    => HeadOf(node) is VariableDeclaration { Kind: not VariableDeclarationKind.Var },
                // B.3.4: a parameter that is a single name does not stand in the way of a variable of that name.
                NodeType.CatchClause => HeadOf(node) is not (null or Identifier),
                _ => false,
            };

            return declares ? new LexicalScope(node, outer) : outer;
        }

        /// <summary>Whether this scope or one around it declares <paramref name="name"/>.</summary>
        internal bool Declares(Key name)
        {
            for (var scope = this; scope is not null; scope = scope.Outer)
            {
                if ((scope._names ??= scope.CollectNames()).Contains(name))
                {
                    return true;
                }
            }

            return false;
        }

        private static Node? HeadOf(Node node) => node switch
        {
            ForStatement statement => statement.Init,
            ForInStatement statement => statement.Left,
            ForOfStatement statement => statement.Left,
            CatchClause clause => clause.Param,
            _ => null,
        };

        private static bool DeclaresAny(SwitchStatement statement)
        {
            foreach (var switchCase in statement.Cases.AsSpan())
            {
                if (DeclaresAny(in switchCase.Consequent))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool DeclaresAny(ref readonly NodeList<Statement> statements)
        {
            foreach (var statement in statements.AsSpan())
            {
                // The body of a labelled statement may be a function.
                if (statement.Type is NodeType.FunctionDeclaration or NodeType.ClassDeclaration or NodeType.LabeledStatement
                    || statement is VariableDeclaration { Kind: not VariableDeclarationKind.Var })
                {
                    return true;
                }
            }

            return false;
        }

        private HashSet<Key> CollectNames()
        {
            var names = new HashSet<Key>();
            switch (_node)
            {
                case BlockStatement block:
                    AddNames(names, DeclarationCacheBuilder.Build(block));
                    break;
                case SwitchStatement statement:
                    // All clauses share one scope.
                    foreach (var switchCase in statement.Cases.AsSpan())
                    {
                        AddNames(names, DeclarationCacheBuilder.Build(switchCase));
                    }

                    break;
                default:
                    var boundNames = new List<Key>();
                    HeadOf(_node).GetBoundNames(boundNames);
                    names.UnionWith(boundNames);
                    break;
            }

            return names;
        }

        private static void AddNames(HashSet<Key> names, DeclarationCache cache)
        {
            foreach (var declaration in cache.Declarations)
            {
                names.UnionWith(declaration.BoundNames);
            }
        }
    }

    private sealed class ModuleRequestRecordComparer : IComparer<ModuleRequest>
    {
        public int Compare(ModuleRequest x, ModuleRequest y)
        {
            return string.Compare(x.Specifier, y.Specifier, StringComparison.Ordinal);
        }
    }

    private sealed class ModuleWalker
    {
        internal List<ImportEntry>? _importEntries;
        internal List<ExportEntry>? _exportEntries;
        internal HashSet<ModuleRequest>? _requestedModules;

        internal void Visit(AstModule module)
        {
            // An import or export declaration is a ModuleItem, so it is only ever a direct child of the module
            // (https://tc39.es/ecma262/#prod-ModuleItem): there is nothing to find below the top level, and
            // descending into every statement and expression only made this the one walk over a module that
            // a deep `a || b || …` chain could overflow.
            foreach (var childNode in module.ChildNodes)
            {
                if (childNode.Type == NodeType.ImportDeclaration)
                {
                    _importEntries ??= [];
                    _requestedModules ??= [];
                    var import = (ImportDeclaration) childNode;
                    import.GetImportEntries(_importEntries, _requestedModules);
                }
                else if (childNode.Type is NodeType.ExportAllDeclaration or NodeType.ExportDefaultDeclaration or NodeType.ExportNamedDeclaration)
                {
                    _exportEntries ??= [];
                    _requestedModules ??= [];
                    var export = (ExportDeclaration) childNode;
                    export.GetExportEntries(_exportEntries, _requestedModules);
                }
            }
        }
    }

    /// <summary>
    /// [[HasTLA]], which is <c>body Contains await</c> (https://tc39.es/ecma262/#sec-parsemodule, step 11): an await
    /// expression, a <c>for await</c> or an <c>await using</c> declaration, found outside every function. A class is
    /// searched as Contains searches a ClassTail (https://tc39.es/ecma262/#sec-static-semantics-contains): its heritage
    /// and its computed keys, and none of its method bodies, field initializers or static blocks.
    /// </summary>
    public static bool HasTopLevelAwait(AstModule module)
    {
        return HasTopLevelAwaitVisitor.Check(module);
    }

    private sealed class HasTopLevelAwaitVisitor
    {
        private bool _hasTopLevelAwait;

        // Visits a part of a class and answers whether the walk has found its await.
        private readonly Func<Node, bool> _visitClassPart;

        // How deep the class whose parts are being visited is, which the delegate cannot be told.
        private int _classDepth;

        private HasTopLevelAwaitVisitor()
        {
            _visitClassPart = node =>
            {
                Visit(node, _classDepth + 1);
                return _hasTopLevelAwait;
            };
        }

        public static bool Check(AstModule module)
        {
            var visitor = new HasTopLevelAwaitVisitor();
            visitor.Visit(module, SyntaxNesting.StartWalk());
            return visitor._hasTopLevelAwait;
        }

        private void Visit(Node node, int depth)
        {
            if (_hasTopLevelAwait)
            {
                return;
            }

            // An await can sit anywhere in an expression, so this walk has to descend into them all.
            SyntaxNesting.CheckLevel(node, depth);

            // Found a top-level await expression
            if (node.Type == NodeType.AwaitExpression)
            {
                _hasTopLevelAwait = true;
                return;
            }

            // Found a top-level for-await-of statement
            if (node is ForOfStatement { Await: true })
            {
                _hasTopLevelAwait = true;
                return;
            }

            // An await using declaration contains the await token, wherever it sits: as a statement, in a block, in a
            // for header or a for-of head. Its disposal is awaited as the enclosing block or the module body ends, so a
            // module whose only await it is has top-level await all the same (sebastienros/jint#4367).
            if (node.Type == NodeType.VariableDeclaration && ((VariableDeclaration) node).Kind == VariableDeclarationKind.AwaitUsing)
            {
                _hasTopLevelAwait = true;
                return;
            }

            // Don't descend into function bodies - those have their own async context
            if (node.Type is NodeType.FunctionDeclaration or NodeType.FunctionExpression or NodeType.ArrowFunctionExpression)
            {
                return;
            }

            // A class's heritage and computed keys are evaluated in the enclosing frame, so an await in either is the
            // module's (sebastienros/jint#4395). Everything else in its body is a function of its own. Decorators are
            // left out: ECMA-262's Contains does not know them, so a module whose only await is in a decorator keeps
            // being evaluated synchronously. ClassDefinition shares the walk and does count them.
            if (node.Type is NodeType.ClassDeclaration or NodeType.ClassExpression)
            {
                var enclosingClassDepth = _classDepth;
                _classDepth = depth;
                ((IClass) node).AnyPartEvaluatedInEnclosingFrame(decorators: false, _visitClassPart);
                _classDepth = enclosingClassDepth;
                return;
            }

            foreach (var childNode in node.ChildNodes)
            {
                Visit(childNode, depth + 1);
                if (_hasTopLevelAwait)
                {
                    return;
                }
            }
        }
    }
}
