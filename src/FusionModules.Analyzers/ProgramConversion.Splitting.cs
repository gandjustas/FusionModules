using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Analyzers;

/// <summary>
/// What an own method of the program gives up: the whole application's registrations, which go
/// back to the program where the method was called, and the service's endpoints, which go to the
/// module, while the method itself stays where it is.
/// </summary>
/// <remarks>
/// <para>
/// An own method that the program calls once, with a block body, splits when every one of its
/// statements that is not the project's alone can be written in the program: what it uses of the
/// method — its <c>this</c> parameter, an alias of the builder's parts, its other parameters — has a
/// counterpart at the call. Such a statement leaves for the program, at the call, under the
/// conditions of the early returns before it; the method keeps the rest and moves with the call.
/// A statement that is not the project's alone but names its code — a linked helper given the
/// service's context — is the service's and stays in the method.
/// </para>
/// <para>
/// Only the project's own methods are split: a method of a project another program shares is not
/// this program's to edit.
/// </para>
/// </remarks>
internal static partial class ProgramConversion
{
    /// <summary>What a reference depends on of where the code runs.</summary>
    private enum LocationDependence
    {
        None,

        /// <summary><c>Assembly.GetExecutingAssembly()</c>: the assembly of the code that calls it.</summary>
        ExecutingAssembly,

        /// <summary>Its caller: <c>[CallerMemberName]</c> and its kind, <c>GetCallingAssembly</c>, a stack trace.</summary>
        CallerInfo,
    }

    private static readonly string[] CallerInfoAttributes =
    [
        "System.Runtime.CompilerServices.CallerMemberNameAttribute",
        "System.Runtime.CompilerServices.CallerFilePathAttribute",
        "System.Runtime.CompilerServices.CallerLineNumberAttribute",
        "System.Runtime.CompilerServices.CallerArgumentExpressionAttribute",
    ];

    /// <summary>What a name, as bound, depends on of where the code runs.</summary>
    private static LocationDependence LocationDependenceOf(ISymbol symbol, SimpleNameSyntax name)
    {
        switch (symbol)
        {
            case IMethodSymbol { Name: "GetExecutingAssembly", ContainingType: { Name: "Assembly", ContainingNamespace: { Name: "Reflection", ContainingNamespace.Name: "System" } } }:
                return LocationDependence.ExecutingAssembly;
            case IMethodSymbol { Name: "GetCallingAssembly", ContainingType: { Name: "Assembly", ContainingNamespace: { Name: "Reflection", ContainingNamespace.Name: "System" } } }:
            case IMethodSymbol { Name: "GetCurrentMethod", ContainingType: { Name: "MethodBase", ContainingNamespace: { Name: "Reflection", ContainingNamespace.Name: "System" } } }:
                return LocationDependence.CallerInfo;
            case INamedTypeSymbol { Name: "StackTrace" or "StackFrame", ContainingNamespace: { Name: "Diagnostics", ContainingNamespace.Name: "System" } }:
                return LocationDependence.CallerInfo;
            default:
                return LocationDependence.None;
        }
    }

    /// <summary>Whether a node calls anything that leaves its caller's information to the compiler.</summary>
    private static bool CallsWithCallerInfo(SyntaxNode node, SemanticModel model, CancellationToken cancellationToken) =>
        node.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(call =>
            model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol method && TakesCallerInfo(method, call));

    /// <summary>Whether a call leaves a caller-information parameter to the compiler: it would say where the call is written.</summary>
    private static bool TakesCallerInfo(IMethodSymbol method, InvocationExpressionSyntax call)
    {
        var parameters = method.Parameters;
        var arguments = call.ArgumentList.Arguments;
        for (var i = arguments.Count; i < parameters.Length; i++)
        {
            // Only an optional string or int left to the compiler can be told the caller: the
            // attributes, costly to read, are read for those alone.
            var parameter = parameters[i];
            if (!parameter.IsOptional ||
                parameter.Type.SpecialType is not (SpecialType.System_String or SpecialType.System_Int32) ||
                !parameter.GetAttributes().Any(attribute => CallerInfoAttributes.Contains(attribute.AttributeClass?.ToDisplayString(), StringComparer.Ordinal)))
            {
                continue;
            }

            var supplied = arguments.Any(argument => argument.NameColon?.Name.Identifier.Text == parameter.Name) ||
                (i < arguments.Count && arguments[i].NameColon is null);
            if (!supplied)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>An own method split at one call: what leaves it, written for the program.</summary>
    private sealed class MethodSplit(MethodDeclarationSyntax declaration, SemanticModel model)
    {
        public MethodDeclarationSyntax Declaration { get; } = declaration;

        public SemanticModel Model { get; } = model;

        public List<StatementSyntax> Leaving { get; } = [];

        /// <summary>Whose code what stays in the method registers: someone else's contract keeps the call to its order rule.</summary>
        public Ownership Ownership { get; set; }

        public List<string> Text { get; } = [];

        public HashSet<string> Namespaces { get; } = new(StringComparer.Ordinal);
    }

    private sealed partial class Analysis
    {
        private readonly Dictionary<InvocationExpressionSyntax, MethodSplit?> _splits = [];

        private readonly HashSet<InvocationExpressionSyntax> _given = [];

        /// <inheritdoc cref="ProgramConversion.Analyze" path="/param[@name='isSolution']"/>
        public Func<IAssemblySymbol, bool> IsSolution { get; init; } = _ => false;

        /// <summary>Whether the fix may edit an own method of this assembly: no other program of the solution calls it.</summary>
        public Func<IAssemblySymbol, bool> IsEditable { get; init; } = _ => false;

        /// <summary>Whether what moves is written out — the fix's need; the analyzer only counts it.</summary>
        public bool WritesCode { get; init; }

        /// <summary>
        /// A chain whose head is a method of the solution's — not a package's — and whose later
        /// links name the project's types: <c>builder.AddRabbitMqEventBus("x").AddSubscription&lt;OwnEvent, OwnHandler&gt;()</c>.
        /// It registers the project's, whatever the head registers by itself.
        /// </summary>
        private bool OwnLinksOnSolutionHead(IMethodSymbol head, List<Call> calls, int first) =>
            !isOwn(head.ContainingAssembly) &&
            IsSolution(head.ContainingAssembly) &&
            !(calls[first].Invocation is { } headCall ? ApplicationWide(head, headCall) : IsApplicationWide(head.Name)) &&
            calls.Skip(first + 1).Any(link =>
                link.Invocation is { } invocation &&
                model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol linked &&
                linked.TypeArguments.Any(NamesOwnType));

        /// <summary>The split of an own method at a call of the program's, or null when it does not split.</summary>
        private MethodSplit? SplitAt(IMethodSymbol called, InvocationExpressionSyntax call, Scope scope)
        {
            if (_splits.TryGetValue(call, out var known))
            {
                return known;
            }

            _splits[call] = null;
            var split = Split(called, call, scope);
            _splits[call] = split;
            return split;
        }

        private MethodSplit? Split(IMethodSymbol called, InvocationExpressionSyntax call, Scope scope)
        {
            var method = (called.ReducedFrom ?? called).OriginalDefinition;

            // Splitting a method is convert's: what it may give back depends on who else calls it,
            // and on what the solution registers around it.
            if (!SolutionWide ||
                called.ReducedFrom is null ||
                !IsEditable(method.ContainingAssembly) ||
                method.Parameters.Length == 0 ||
                OnlyDeclaration(method) is not (MethodDeclarationSyntax { Body: { } body } declaration, { } methodModel) ||
                call.Expression is not MemberAccessExpressionSyntax access ||
                CallReceiver(call, access, method.Parameters[0].Type) is not { } receiver)
            {
                return null;
            }

            // What each statement is, first: most methods that mix in the whole application's
            // calls keep nothing of the service's, and need no more reading than this.
            var kinds = new List<(StatementSyntax Statement, bool Leaves, ExpressionSyntax? Condition)>();
            var keepsOwn = false;
            var foreign = false;
            foreach (var statement in body.Statements)
            {
                var ownership = _statements.TryGetValue(method, out var known)
                    ? known.TryGetValue(statement, out var read) ? read : Ownership.Own
                    : OwnershipOf(statement, methodModel);
                // The analyzer counts; whether a call that is not the service's alone names its code
                // — and stays in the method — is the fix's to read.
                bool namesOwn;
                namesOwn = ownership == Ownership.NotOwn && WritesCode && NamesOwnTypes(statement, methodModel);

                var condition = EarlyReturn(statement);
                if (condition is not null && ownership == Ownership.NotOwn && !namesOwn)
                {
                    return null;
                }

                var leaves = condition is null && ownership == Ownership.NotOwn && !namesOwn;
                keepsOwn |= condition is not null || (!leaves && statement is not (LocalDeclarationStatementSyntax or ReturnStatementSyntax));
                if (!leaves && ownership == Ownership.ForeignContract)
                {
                    foreign = true;
                }
                kinds.Add((statement, leaves, condition));
            }

            if (!keepsOwn)
            {
                return null;
            }

            // The analyzer stops here: whether every leaving statement can be written in the
            // program, the fix finds out, and may then move the call no more than 0.4.1 did.
            var remains = foreign ? Ownership.ForeignContract : Ownership.Own;
            if (!WritesCode)
            {
                return new MethodSplit(declaration, methodModel) { Ownership = remains };
            }

            if ((kinds.Any(kind => kind.Leaves) &&
                 call.Ancestors().TakeWhile(ancestor => ancestor is not (GlobalStatementSyntax or BlockSyntax)).Any(ancestor => ancestor is IfStatementSyntax or AnonymousFunctionExpressionSyntax)) ||
                CallsOf(method, declaration.SyntaxTree) != 1)
            {
                return null;
            }

            // The method as its own compilation sees it: another project's symbols, seen from the
            // program, are not the ones its body binds to.
            if (methodModel.GetDeclaredSymbol(declaration, cancellationToken) is not IMethodSymbol declared)
            {
                return null;
            }

            var self = declared.Parameters[0];
            var arguments = Arguments(declared, call);
            if (arguments is null)
            {
                return null;
            }

            // Locals that are another name for a part of the builder: var services = builder.Services.
            var aliases = new Dictionary<ILocalSymbol, string>(SymbolEqualityComparer.Default);
            foreach (var statement in body.Statements)
            {
                if (statement is LocalDeclarationStatementSyntax { Declaration.Variables: { Count: 1 } variables } &&
                    variables[0].Initializer?.Value is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax aliased, Name.Identifier.Text: var part and ("Services" or "Configuration" or "Environment") } &&
                    SymbolEqualityComparer.Default.Equals(methodModel.GetSymbolInfo(aliased, cancellationToken).Symbol, self) &&
                    methodModel.GetDeclaredSymbol(variables[0], cancellationToken) is ILocalSymbol local)
                {
                    aliases[local] = receiver + "." + part;
                }
            }

            var split = new MethodSplit(declaration, methodModel) { Ownership = remains };
            var context = new Translation(self, receiver, aliases, arguments, declared.ContainingType, methodModel);
            var guards = new List<string>();
            var pending = new List<string>();
            var pendingGuard = string.Empty;
            foreach (var (statement, leaves, condition) in kinds)
            {
                if (condition is not null)
                {
                    // What leaves after it ran only when it did not return.
                    guards.Add(Translate(condition, context, split.Namespaces) is { } translated ? "!(" + translated.Trim() + ")" : string.Empty);
                    continue;
                }

                if (!leaves)
                {
                    continue;
                }

                if (statement.DescendantNodes().OfType<ReturnStatementSyntax>().Any() ||
                    Translate(statement, context, split.Namespaces) is not { } text)
                {
                    return null;
                }

                var guard = string.Join(" && ", guards);
                if (guards.Any(part => part.Length == 0))
                {
                    return null;
                }

                if (guard != pendingGuard)
                {
                    Flush();
                    pendingGuard = guard;
                }

                pending.Add(text);
                split.Leaving.Add(statement);
            }

            Flush();
            return split;

            void Flush()
            {
                if (pending.Count == 0)
                {
                    return;
                }

                split.Text.Add(pendingGuard.Length == 0
                    ? string.Concat(pending)
                    : $"if ({pendingGuard})\n{{\n{string.Concat(pending.Select(text => Indented(text, "    ")))}}}\n");
                pending.Clear();
            }
        }

        /// <summary>
        /// What a call is made on, in the program's terms: <c>builder</c>, <c>builder.Services</c>,
        /// or — for a link of a chain whose every call returns the collection — the chain's start.
        /// </summary>
        private string? CallReceiver(InvocationExpressionSyntax call, MemberAccessExpressionSyntax access, ITypeSymbol expected)
        {
            var receiver = access.Expression;
            while (receiver is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax inner } &&
                   model.GetTypeInfo(receiver, cancellationToken).Type is { } returned &&
                   IsOrImplements(returned, expected as INamedTypeSymbol))
            {
                receiver = inner.Expression;
            }

            return receiver is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax } &&
                   model.GetTypeInfo(receiver, cancellationToken).Type is { } type &&
                   (SymbolEqualityComparer.Default.Equals(type, expected) || IsOrImplements(type, expected as INamedTypeSymbol))
                ? receiver.WithoutTrivia().ToString()
                : null;
        }

        /// <summary>The call's arguments by parameter, as written: only names and member accesses, which mean the same wherever they are written again.</summary>
        private Dictionary<IParameterSymbol, string>? Arguments(IMethodSymbol method, InvocationExpressionSyntax call)
        {
            var result = new Dictionary<IParameterSymbol, string>(SymbolEqualityComparer.Default);
            var parameters = method.Parameters.Skip(1).ToList();
            var arguments = call.ArgumentList.Arguments;
            for (var i = 0; i < arguments.Count; i++)
            {
                var parameter = arguments[i].NameColon is { } named
                    ? parameters.FirstOrDefault(candidate => candidate.Name == named.Name.Identifier.Text)
                    : i < parameters.Count ? parameters[i] : null;
                if (parameter is null)
                {
                    return null;
                }

                if (arguments[i].Expression is IdentifierNameSyntax or MemberAccessExpressionSyntax or LiteralExpressionSyntax)
                {
                    result[parameter] = arguments[i].Expression.WithoutTrivia().ToString();
                }
            }

            return result;
        }

        /// <summary>
        /// Whether a statement names the service's types — as type arguments, in <c>typeof</c>, in what
        /// it constructs: a helper given the service's context is the service's (eShop's
        /// <c>AddMigration&lt;OrderingContext, …&gt;</c>). A call of an own method alone is not: an own
        /// method that is the whole application's — <c>AddAuthenticationServices()</c> — leaves.
        /// </summary>
        private bool NamesOwnTypes(SyntaxNode statement, SemanticModel statementModel)
        {
            foreach (var name in statement.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                switch (statementModel.GetSymbolInfo(name, cancellationToken).Symbol)
                {
                    case ITypeSymbol type when NamesOwnType(type):
                        return true;
                    case IMethodSymbol method when method.TypeArguments.Any(NamesOwnType):
                        return true;

                    // An own method as a link of a chain, on what the head returned — eShop's
                    // AddRabbitMqEventBus(…).AddEventBusSubscriptions() — subscribes the service (R1.07).
                    case IMethodSymbol link when isOwn(link.ContainingAssembly) &&
                                                 name.Parent is MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax } access &&
                                                 access.Name == name:
                        return true;
                }
            }

            return false;
        }

        /// <summary>How many calls of the method the program and the method's own file make.</summary>
        private int CallsOf(IMethodSymbol method, SyntaxTree tree)
        {
            var count = 0;
            foreach (var searched in new[] { root.SyntaxTree, tree }.Distinct())
            {
                var searchedModel = searched == root.SyntaxTree ? model : Models(searched);
                if (searchedModel is null)
                {
                    return -1;
                }

                foreach (var invocation in searched.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } && name == method.Name ||
                        invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: var simple } && simple == method.Name)
                    {
                        if (searchedModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol bound &&
                            SymbolEqualityComparer.Default.Equals((bound.ReducedFrom ?? bound).OriginalDefinition, method))
                        {
                            count++;
                        }
                    }
                }
            }

            return count;
        }

        /// <summary>A method's one declaration with its model, or nulls when it has none or several.</summary>
        private (SyntaxNode? Declaration, SemanticModel? Model) OnlyDeclaration(IMethodSymbol method) =>
            Declarations(method) is { Count: 1 } declarations ? (declarations[0].Declaration, declarations[0].Model) : (null, null);

        /// <summary>The semantic model already made for a tree read through <see cref="Declarations"/>.</summary>
        private SemanticModel? Models(SyntaxTree tree) => _models.TryGetValue(tree, out var known) ? known : null;

        /// <summary>Whose code a statement of an own method registers, as <see cref="Body"/> reads a body.</summary>
        private Ownership OwnershipOf(SyntaxNode statement, SemanticModel statementModel)
        {
            var ownership = Ownership.Own;
            foreach (var invocation in statement.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                if (statementModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol called)
                {
                    continue;
                }

                var registered = isOwn(called.ContainingAssembly) || OnContainer(called)
                    ? Owns(called, invocation, statementModel, scope: null, depth: 1)
                    : Receiver(called) is { } receiver && types.ApplicationWideReceivers.Contains(receiver.OriginalDefinition)
                        ? Ownership.NotOwn
                        : Ownership.Own;
                if (registered > ownership)
                {
                    ownership = registered;
                }
            }

            return ownership;
        }

        /// <summary><c>if (condition) { …; return; }</c> without an else: its condition.</summary>
        private static ExpressionSyntax? EarlyReturn(StatementSyntax statement) =>
            statement is IfStatementSyntax { Else: null } conditional &&
            (conditional.Statement is ReturnStatementSyntax ||
             conditional.Statement is BlockSyntax { Statements: { Count: > 0 } statements } && statements.Last() is ReturnStatementSyntax) &&
            !conditional.Statement.DescendantNodes().OfType<ReturnStatementSyntax>().Skip(conditional.Statement is BlockSyntax ? 1 : 0).Any()
                ? conditional.Condition
                : null;

        /// <summary>What a statement or expression of an own method refers to, and how it is written in the program.</summary>
        private sealed class Translation(
            IParameterSymbol self,
            string receiver,
            Dictionary<ILocalSymbol, string> aliases,
            Dictionary<IParameterSymbol, string> arguments,
            INamedTypeSymbol declaringType,
            SemanticModel model)
        {
            public IParameterSymbol Self { get; } = self;

            public string Receiver { get; } = receiver;

            public Dictionary<ILocalSymbol, string> Aliases { get; } = aliases;

            public Dictionary<IParameterSymbol, string> Arguments { get; } = arguments;

            public INamedTypeSymbol DeclaringType { get; } = declaringType;

            public SemanticModel Model { get; } = model;
        }

        /// <summary>
        /// A node of an own method written for the program, or null when something in it has no
        /// counterpart there: a local of the method's, a parameter not passed as a name, a member
        /// the program cannot reach.
        /// </summary>
        private string? Translate(SyntaxNode node, Translation context, HashSet<string> namespaces)
        {
            if (CallsWithCallerInfo(node, context.Model, cancellationToken))
            {
                return null;
            }

            var replacements = new Dictionary<SyntaxNode, string>();
            var programAssembly = model.Compilation.Assembly;
            var methodAssembly = context.DeclaringType.ContainingAssembly;
            foreach (var descendant in node.DescendantNodesAndSelf())
            {
                if (descendant is ThisExpressionSyntax or BaseExpressionSyntax)
                {
                    return null;
                }

                if (descendant is not SimpleNameSyntax name || name.Parent is NameColonSyntax || replacements.Keys.Any(key => key.Span.Contains(name.Span)))
                {
                    continue;
                }

                var info = context.Model.GetSymbolInfo(name, cancellationToken);
                if (info.Symbol is not { } symbol)
                {
                    if (name.Identifier.Text == "nameof" || name is IdentifierNameSyntax { IsVar: true })
                    {
                        continue;
                    }

                    return null;
                }

                switch (LocationDependenceOf(symbol, name))
                {
                    case LocationDependence.CallerInfo:
                        return null;
                    case LocationDependence.ExecutingAssembly when name.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax executing }:
                        if (!PubliclyReachable(context.DeclaringType, methodAssembly, programAssembly))
                        {
                            return null;
                        }

                        replacements[executing] = $"typeof({context.DeclaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}).Assembly";
                        continue;
                }

                switch (symbol)
                {
                    case IParameterSymbol parameter when SymbolEqualityComparer.Default.Equals(parameter, context.Self):
                        replacements[name] = context.Receiver;
                        continue;
                    case IParameterSymbol parameter:
                        if (DeclaredWithin(parameter, node))
                        {
                            continue;
                        }

                        if (!context.Arguments.TryGetValue(parameter, out var argument))
                        {
                            return null;
                        }

                        replacements[name] = argument;
                        continue;
                    case ILocalSymbol local:
                        if (DeclaredWithin(local, node))
                        {
                            continue;
                        }

                        if (!context.Aliases.TryGetValue(local, out var alias))
                        {
                            return null;
                        }

                        replacements[name] = alias;
                        continue;
                    case IRangeVariableSymbol or IMethodSymbol { MethodKind: MethodKind.LocalFunction }:
                        if (!DeclaredWithin(symbol, node))
                        {
                            return null;
                        }

                        continue;
                    case INamespaceSymbol:
                        continue;
                }

                if (!PubliclyReachable(symbol, methodAssembly, programAssembly))
                {
                    return null;
                }

                INamespaceSymbol? imported = symbol switch
                {
                    IMethodSymbol { ReducedFrom: not null } extension => extension.ContainingType.ContainingNamespace,
                    IMethodSymbol { ContainingType.IsExtension: true } member => member.ContainingType.ContainingNamespace,
                    INamedTypeSymbol type when !(name.Parent is QualifiedNameSyntax qualified && qualified.Right == name) &&
                                               !(name.Parent is MemberAccessExpressionSyntax access && access.Name == name) => type.ContainingNamespace,
                    _ => null,
                };

                if (imported is { IsGlobalNamespace: false })
                {
                    namespaces.Add(imported.ToDisplayString());
                }
            }

            // The analyzer only asks whether it can be written; the fix writes it.
            if (!WritesCode)
            {
                return string.Empty;
            }

            var rewritten = node.ReplaceNodes(replacements.Keys, (original, _) => SyntaxFactory.ParseExpression(replacements[original]).WithTriviaFrom(original));
            return Dedented(rewritten.ToFullString());
        }

        /// <summary>
        /// Whether the program can reach a symbol: from its own assembly, anything not private;
        /// from another, what is public all the way out.
        /// </summary>
        private static bool PubliclyReachable(ISymbol symbol, IAssemblySymbol methodAssembly, IAssemblySymbol programAssembly)
        {
            var assembly = symbol.ContainingAssembly;
            if (assembly is null || !SymbolEqualityComparer.Default.Equals(assembly, methodAssembly))
            {
                return true;
            }

            var sameAssembly = SymbolEqualityComparer.Default.Equals(methodAssembly, programAssembly);
            for (var current = symbol is IMethodSymbol { ReducedFrom: { } extension } ? extension : symbol;
                 current is not null && current is not INamespaceSymbol;
                 current = current.ContainingType)
            {
                if (current is IParameterSymbol or ILocalSymbol)
                {
                    return true;
                }

                var accessible = sameAssembly
                    ? current.DeclaredAccessibility is not (Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal)
                    : current.DeclaredAccessibility == Accessibility.Public;
                if (!accessible)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// The own methods of the application that the program calls in its pipeline and that map
        /// the service's endpoints among the middleware: those mappings leave them for the module.
        /// </summary>
        private void SplitPipelines(List<Entry> body, Scope scope, int from, int end, HashSet<SyntaxNode> movedNodes)
        {
            for (var i = from; i < end && SolutionWide; i++)
            {
                var entry = body[i];
                if (movedNodes.Contains(entry.Statement) ||
                    entry.Chain is not (var start, { Count: 1 } calls) ||
                    !SymbolEqualityComparer.Default.Equals(entry.StartSymbol, scope.App) ||
                    calls[0].Invocation is not { } call ||
                    model.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol { ReducedFrom: not null } called ||
                    !IsEditable(called.ContainingAssembly))
                {
                    continue;
                }

                var method = called.ReducedFrom!.OriginalDefinition;
                if (OnlyDeclaration(method) is not (MethodDeclarationSyntax { Body: { } methodBody } declaration, { } methodModel) ||
                    method.Parameters.Length != 1 ||
                    !methodBody.Statements.Any(statement =>
                        statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax mapped } &&
                        Chain(mapped) is ({ Identifier.ValueText: var startName }, { Count: > 0 }) &&
                        startName == declaration.ParameterList.Parameters[0].Identifier.ValueText))
                {
                    continue;
                }

                if (methodModel.GetDeclaredSymbol(declaration, cancellationToken) is not IMethodSymbol declared)
                {
                    continue;
                }

                var self = declared.Parameters[0];
                var taken = new List<MovedStatement>();
                foreach (var statement in methodBody.Statements)
                {
                    if (statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation } &&
                        Chain(invocation) is (var mappingStart, var mappingCalls) &&
                        SymbolEqualityComparer.Default.Equals(methodModel.GetSymbolInfo(mappingStart, cancellationToken).Symbol, self) &&
                        MappingOf(statement, mappingStart, mappingCalls, self, methodModel, declared.ContainingType) is { } mapping)
                    {
                        taken.Add(new MovedStatement(statement, mapping) { Model = methodModel, Order = entry.Statement.SpanStart });
                    }
                }

                if (taken.Count == 0 || CallsOf(method, declaration.SyntaxTree) != 1)
                {
                    continue;
                }

                Plan.Mappings.AddRange(taken);
                Plan.EditOf(declaration.SyntaxTree).Removed.AddRange(taken.Select(statement => statement.Node));
                Plan.Anchors.Add(entry.Statement);
            }
        }

        /// <summary>A statement of an own pipeline method that maps the service's endpoint, with its rewrites for the module; null for anything else.</summary>
        private System.Collections.Immutable.ImmutableArray<KeyValuePair<SyntaxNode, ModuleRewrite>>? MappingOf(
            StatementSyntax statement, IdentifierNameSyntax start, List<Call> calls, IParameterSymbol self, SemanticModel methodModel, INamedTypeSymbol declaringType)
        {
            if (calls.Count == 0 ||
                calls[0].Invocation is not { } first ||
                methodModel.GetSymbolInfo(first, cancellationToken).Symbol is not IMethodSymbol firstMethod ||
                !OnRouteBuilder(firstMethod))
            {
                return null;
            }

            var own = false;
            foreach (var call in calls)
            {
                if (call.Invocation is not { } invocation)
                {
                    continue;
                }

                if (methodModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol called ||
                    ApplicationWide(called, invocation, mapping: true))
                {
                    return null;
                }

                own |= isOwn(called.ContainingAssembly) ||
                    called.TypeArguments.Any(NamesOwnType) ||
                    invocation.ArgumentList.Arguments.Any(argument => argument.Expression is AnonymousFunctionExpressionSyntax);
            }

            if (!own)
            {
                return null;
            }

            if (CallsWithCallerInfo(statement, methodModel, cancellationToken))
            {
                return null;
            }

            var rewrites = new Dictionary<SyntaxNode, ModuleRewrite> { [start] = ModuleRewrite.Endpoints };
            var programAssembly = model.Compilation.Assembly;
            foreach (var name in statement.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name == start || name.Parent is NameColonSyntax || name is IdentifierNameSyntax { IsVar: true })
                {
                    continue;
                }

                if (methodModel.GetSymbolInfo(name, cancellationToken).Symbol is not { } symbol)
                {
                    return null;
                }

                switch (LocationDependenceOf(symbol, name))
                {
                    case LocationDependence.CallerInfo:
                        return null;
                    case LocationDependence.ExecutingAssembly when name.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax executing }:
                        rewrites[executing] = ModuleRewrite.ModuleAssembly;
                        continue;
                }

                if (symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or IMethodSymbol { MethodKind: MethodKind.LocalFunction })
                {
                    if (!DeclaredWithin(symbol, statement))
                    {
                        return null;
                    }

                    continue;
                }

                if (symbol is not INamespaceSymbol && !PubliclyReachable(symbol, declaringType.ContainingAssembly, programAssembly))
                {
                    return null;
                }
            }

            return [.. rewrites];
        }

        /// <summary>What leaves the own methods that moving statements call: written into the program at the call, removed from the method.</summary>
        private void Give(Candidate candidate)
        {
            var nodes = candidate.Pieces.IsEmpty ? [candidate.Node] : candidate.Pieces.Select(piece => piece.Node);
            foreach (var invocation in nodes.SelectMany(node => node.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()))
            {
                // A link of a chain holds the calls before it: each gives back once.
                if (!_splits.TryGetValue(invocation, out var split) || split is null || split.Leaving.Count == 0 || !_given.Add(invocation))
                {
                    continue;
                }

                var anchor = candidate.Entry?.Removable ?? candidate.Node;
                if (!Plan.Inserted.TryGetValue(anchor, out var inserted))
                {
                    Plan.Inserted[anchor] = inserted = [];
                }

                inserted.AddRange(split.Text);
                Plan.ProgramNamespaces.UnionWith(split.Namespaces);
                Plan.EditOf(split.Declaration.SyntaxTree).Removed.AddRange(split.Leaving);
            }
        }
    }

    /// <summary>Text with the indentation its lines share taken off, without leading blank lines, ending in a line break.</summary>
    internal static string Dedented(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        while (lines.Count > 0 && lines[0].Trim().Length == 0)
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var indent = lines.Where(line => line.Trim().Length > 0).Select(line => line.Length - line.TrimStart().Length).DefaultIfEmpty(0).Min();
        return string.Concat(lines.Select(line => (line.Length >= indent ? line.Substring(indent) : line.TrimStart()) + "\n"));
    }

    private static string Indented(string text, string indent) =>
        string.Concat(text.TrimEnd('\n').Split('\n').Select(line => (line.Length == 0 ? string.Empty : indent + line) + "\n"));
}
