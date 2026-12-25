using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Analyzers;

/// <summary>
/// The program's startup work: what runs between <c>Build()</c> and <c>Run()</c> and uses the
/// application only as a host — its services, environment and configuration, or passed to code
/// that takes an <c>IHost</c>. It goes into the module's <c>StartupWork</c>, an
/// <c>IHostedLifecycleService</c> registered first in the module, and runs in <c>StartingAsync</c>
/// in the program's order: before the host starts the other hosted services and the server, as it
/// ran before <c>Run()</c>.
/// </summary>
/// <remarks>
/// <para>
/// An own method that takes the application as a <c>WebApplication</c> or an
/// <c>IApplicationBuilder</c> and uses it only for its services is retyped to take an <c>IHost</c>.
/// A shared one is not this program's to edit: awaited, it is startup work that cannot move, and
/// then none of the program's startup work moves — its order (migrations before seeding) is kept
/// whole or not at all.
/// </para>
/// <para>
/// A statement that also builds the pipeline — middleware and a migration in one <c>if</c> — is
/// not startup work and stays: dividing it is <c>convert</c>'s.
/// </para>
/// </remarks>
internal static partial class ProgramConversion
{
    private const string HostMetadataName = "Microsoft.Extensions.Hosting.IHost";
    private const string HostedLifecycleServiceMetadataName = "Microsoft.Extensions.Hosting.IHostedLifecycleService";

    /// <summary>What a statement after <c>Build()</c> is to the startup work.</summary>
    private enum StartupKind
    {
        /// <summary>Not startup work: the pipeline, or nothing of the application's.</summary>
        None,

        /// <summary>Startup work that can move.</summary>
        Movable,

        /// <summary>Startup work that cannot: it keeps the rest of it in the program.</summary>
        Blocked,
    }

    private sealed class StartupStatement
    {
        public StartupKind Kind { get; set; }

        public Dictionary<SyntaxNode, ModuleRewrite> Rewrites { get; } = [];

        public List<KeyValuePair<InvocationExpressionSyntax, string>> Tokens { get; } = [];

        public List<(SyntaxTree Tree, SyntaxNode Node, string Text)> Retyped { get; } = [];
    }

    private sealed partial class Analysis
    {
        /// <summary>The program's startup work, whole, when all of it can move.</summary>
        private void TakeStartupWork(List<Entry> body, Scope scope, int from, int end, HashSet<SyntaxNode> movedNodes)
        {
            if (scope.App is null || types.Host is null || types.HostedLifecycleService is null)
            {
                return;
            }

            var work = new List<(Entry Entry, StartupStatement Statement)>();
            for (var i = from; i < end; i++)
            {
                if (movedNodes.Contains(body[i].Statement) ||
                    !body[i].Statement.DescendantTokens().Any(token => token.ValueText == scope.App.Name) ||
                    !Portable(body[i].Statement))
                {
                    continue;
                }

                var statement = Startup(body[i].Statement, scope);
                if (statement.Kind == StartupKind.Blocked)
                {
                    return;
                }

                if (statement.Kind == StartupKind.Movable)
                {
                    work.Add((body[i], statement));
                }
            }

            foreach (var (entry, statement) in work)
            {
                Plan.StartupWork.Add(new MovedStatement(entry.Statement, ImmutableArray.CreateRange(statement.Rewrites))
                {
                    TokenArguments = ImmutableArray.CreateRange(statement.Tokens),
                    Order = entry.Statement.SpanStart,
                });
                Plan.Removed.Add(entry.Removable);
                Plan.StartupUsesEnvironment |= statement.Rewrites.ContainsValue(ModuleRewrite.StartupEnvironment);
                Plan.StartupUsesConfiguration |= statement.Rewrites.ContainsValue(ModuleRewrite.StartupConfiguration);
                foreach (var (tree, node, text) in statement.Retyped)
                {
                    var edit = Plan.EditOf(tree);
                    if (!edit.Replaced.Any(pair => pair.Key == node))
                    {
                        edit.Replaced.Add(new KeyValuePair<SyntaxNode, string>(node, text));
                    }

                    edit.Namespaces.Add("Microsoft.Extensions.Hosting");
                    if (text.Contains("GetRequiredService<", StringComparison.Ordinal))
                    {
                        edit.Namespaces.Add("Microsoft.Extensions.DependencyInjection");
                    }

                    if (text.Contains("ILoggerFactory", StringComparison.Ordinal))
                    {
                        edit.Namespaces.Add("Microsoft.Extensions.Logging");
                    }

                    if (text.Contains("IWebHostEnvironment", StringComparison.Ordinal))
                    {
                        edit.Namespaces.Add("Microsoft.AspNetCore.Hosting");
                    }
                }
            }

            if (work.Count > 0)
            {
                Plan.StartupHostName = scope.App.Name;
            }
        }

        /// <summary>What one statement after <c>Build()</c> is to the startup work.</summary>
        private StartupStatement Startup(StatementSyntax statement, Scope scope)
        {
            var result = new StartupStatement();
            var hostUses = 0;
            var pipeline = false;
            var blocked = false;
            // Only the names spelled as the application are bound: binding every name of a
            // statement binds its lambdas too, and the pipeline's statements are full of them.
            var appName = scope.App!.Name;
            foreach (var name in statement.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (name.Identifier.ValueText != appName ||
                    !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name, cancellationToken).Symbol, scope.App))
                {
                    continue;
                }

                if (name.Parent is MemberAccessExpressionSyntax access && access.Expression == name)
                {
                    if (access.Parent is InvocationExpressionSyntax invoked && invoked.Expression == access)
                    {
                        Passed(invoked, null);
                        continue;
                    }

                    switch (access.Name.Identifier.Text)
                    {
                        case "Environment":
                            result.Rewrites[access] = ModuleRewrite.StartupEnvironment;
                            hostUses++;
                            break;
                        case "Configuration":
                            result.Rewrites[access] = ModuleRewrite.StartupConfiguration;
                            hostUses++;
                            break;
                        case "Services":
                            hostUses++;
                            break;
                        default:
                            pipeline = true;
                            break;
                    }

                    continue;
                }

                if (name.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } } argument)
                {
                    Passed(call, argument);
                    continue;
                }

                pipeline = true;
            }

            if (hostUses == 0 && !blocked)
            {
                return result;
            }

            if (pipeline)
            {
                result.Kind = blocked ? StartupKind.Blocked : StartupKind.None;
                return result;
            }

            if (blocked ||
                statement is not (ExpressionStatementSyntax or IfStatementSyntax { Else: null } or UsingStatementSyntax or TryStatementSyntax or BlockSyntax) ||
                // `return` ends the program where it stands, and only the module's work in the module.
                statement.DescendantNodes(node => node is not AnonymousFunctionExpressionSyntax).Any(node => node is ReturnStatementSyntax) ||
                !Movable(statement, scope, result.Rewrites))
            {
                result.Kind = StartupKind.Blocked;
                return result;
            }

            foreach (var invocation in statement.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (!invocation.Ancestors().TakeWhile(ancestor => ancestor != statement).Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax) &&
                    model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol called &&
                    UnsuppliedToken(called, invocation) is { } token)
                {
                    result.Tokens.Add(new KeyValuePair<InvocationExpressionSyntax, string>(invocation, token));
                }
            }

            result.Kind = StartupKind.Movable;
            return result;

            // The application passed to a method: as a host, fine; to an own method that only
            // wants its services, fine once retyped; awaited by shared code, startup work that
            // cannot move; anything else, the pipeline.
            void Passed(InvocationExpressionSyntax call, ArgumentSyntax? argument)
            {
                if (model.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol called)
                {
                    pipeline = true;
                    return;
                }

                // In the method's own terms: an extension's receiver is its first parameter.
                var unreduced = called.ReducedFrom ?? called;
                var parameter = argument is null
                    ? called.ReducedFrom?.Parameters.FirstOrDefault()
                    : ParameterOf(unreduced, call, argument, offset: called.ReducedFrom is null ? 0 : 1);
                if (parameter is null)
                {
                    pipeline = true;
                    return;
                }

                if (SymbolEqualityComparer.Default.Equals(parameter.Type, types.Host))
                {
                    hostUses++;
                    return;
                }

                var solution = isOwn(called.ContainingAssembly) || IsSolution(called.ContainingAssembly);
                if ((IsEditable(called.ContainingAssembly) || (Callers is not null && IsSolution(called.ContainingAssembly))) &&
                    Retype(called, parameter, result.Retyped, depth: 0))
                {
                    hostUses++;
                    return;
                }

                if (solution && Awaited(call, statement))
                {
                    blocked = true;
                    return;
                }

                pipeline = true;
            }
        }

        /// <summary>Whether a call is awaited, itself or through what it returns.</summary>
        private static bool Awaited(InvocationExpressionSyntax call, StatementSyntax statement) =>
            call.Ancestors().TakeWhile(ancestor => ancestor != statement).Any(ancestor => ancestor is AwaitExpressionSyntax) ||
            (call.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "Wait" or "GetAwaiter" });

        /// <summary>The parameter an argument is passed to.</summary>
        private static IParameterSymbol? ParameterOf(IMethodSymbol method, InvocationExpressionSyntax call, ArgumentSyntax argument, int offset)
        {
            if (argument.NameColon is { } named)
            {
                return method.Parameters.FirstOrDefault(parameter => parameter.Name == named.Name.Identifier.Text);
            }

            var index = call.ArgumentList.Arguments.IndexOf(argument) + offset;
            return index >= offset && index < method.Parameters.Length ? method.Parameters[index] : null;
        }

        /// <summary>
        /// The members of <c>WebApplication</c> a retyped method may still use, as an <c>IHost</c>
        /// reads them: the same objects — the logger of the same category, the configuration and
        /// environment the host registered, its lifetime.
        /// </summary>
        private static string? AsHost(string parameter, string member) => member switch
        {
            "Logger" => $"{parameter}.Services.GetRequiredService<ILoggerFactory>().CreateLogger({parameter}.Services.GetRequiredService<IHostEnvironment>().ApplicationName ?? \"WebApplication\")",
            "Configuration" => $"{parameter}.Services.GetRequiredService<IConfiguration>()",
            "Environment" => $"{parameter}.Services.GetRequiredService<IWebHostEnvironment>()",
            "Lifetime" => $"{parameter}.Services.GetRequiredService<IHostApplicationLifetime>()",
            _ => null,
        };

        /// <summary>
        /// An own method that takes the application as a <c>WebApplication</c> or an
        /// <c>IApplicationBuilder</c> and uses it only for its services, written to take an
        /// <c>IHost</c>: its parameter's type, its return type when it returns the parameter, and
        /// <c>ApplicationServices</c> as <c>Services</c>. A <c>WebApplication</c>'s logger,
        /// configuration, environment and lifetime are read from its services, and the
        /// application passed on to another such method retypes that one too.
        /// </summary>
        /// <remarks>
        /// A method another program calls too — of a project another program shares — only for
        /// dotnet modules convert, which sees every caller (<see cref="Callers"/>): each passes
        /// something that is an <c>IHost</c>, and none uses what it returns, when that changes.
        /// </remarks>
        private bool Retype(IMethodSymbol called, IParameterSymbol parameter, List<(SyntaxTree Tree, SyntaxNode Node, string Text)> retyped, int depth)
        {
            if (depth > 3)
            {
                return false;
            }

            var method = (called.ReducedFrom ?? called).OriginalDefinition;
            var index = parameter.Ordinal;
            if (parameter.Type is not INamedTypeSymbol parameterType ||
                !(SymbolEqualityComparer.Default.Equals(parameterType, types.WebApplication) || SymbolEqualityComparer.Default.Equals(parameterType, types.ApplicationBuilder)) ||
                OnlyDeclaration(method) is not (MethodDeclarationSyntax { Body: { } body } declaration, { } methodModel) ||
                index >= declaration.ParameterList.Parameters.Count ||
                declaration.ParameterList.Parameters[index].Type is not { } typeSyntax)
            {
                return false;
            }

            if (methodModel.GetDeclaredSymbol(declaration, cancellationToken) is not IMethodSymbol own)
            {
                return false;
            }

            var declared = own.Parameters[index];
            var isApplication = SymbolEqualityComparer.Default.Equals(parameterType, types.WebApplication);
            var services = isApplication ? "Services" : "ApplicationServices";
            var edits = new List<(SyntaxTree, SyntaxNode, string)> { (declaration.SyntaxTree, typeSyntax, "IHost") };
            foreach (var name in body.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!SymbolEqualityComparer.Default.Equals(methodModel.GetSymbolInfo(name, cancellationToken).Symbol, declared))
                {
                    continue;
                }

                if (name.Parent is MemberAccessExpressionSyntax access && access.Expression == name && access.Name.Identifier.Text == services)
                {
                    if (services == "ApplicationServices")
                    {
                        edits.Add((declaration.SyntaxTree, access.Name, "Services"));
                    }

                    continue;
                }

                if (isApplication && Callers is not null &&
                    name.Parent is MemberAccessExpressionSyntax member && member.Expression == name &&
                    AsHost(name.Identifier.ValueText, member.Name.Identifier.ValueText) is { } read)
                {
                    edits.Add((declaration.SyntaxTree, member, read));
                    continue;
                }

                if (name.Parent is ReturnStatementSyntax or ArrowExpressionClauseSyntax)
                {
                    continue;
                }

                // Passed on: to a method that takes a host already, or one that can be retyped too.
                if (Callers is not null &&
                    PassedTo(name, methodModel) is ({ } next, { } nextParameter) &&
                    (SymbolEqualityComparer.Default.Equals(nextParameter.Type, types.Host) ||
                     (IsSolution(next.ContainingAssembly) && Retype(next, nextParameter, edits, depth + 1))))
                {
                    continue;
                }

                return false;
            }

            var returned = ReturnedType(own);
            if (SymbolEqualityComparer.Default.Equals(returned, declared.Type))
            {
                // Task<IApplicationBuilder> of an async method that returns what it was given (EcommerceDDD's SeedProductCatalogAsync): its argument.
                var written = !SymbolEqualityComparer.Default.Equals(returned, own.ReturnType) && declaration.ReturnType is { } task
                    ? task.DescendantNodesAndSelf().OfType<GenericNameSyntax>().First().TypeArgumentList.Arguments[0]
                    : declaration.ReturnType;
                edits.Add((declaration.SyntaxTree, written, "IHost"));
            }
            else if (own.ReturnType.SpecialType != SpecialType.System_Void &&
                     !(own.ReturnType is INamedTypeSymbol { Name: "Task" or "ValueTask", IsGenericType: false, ContainingNamespace.Name: "Tasks" }) &&
                     body.DescendantNodes().OfType<ReturnStatementSyntax>().Any(statement =>
                         statement.Expression is IdentifierNameSyntax expression &&
                         SymbolEqualityComparer.Default.Equals(methodModel.GetSymbolInfo(expression, cancellationToken).Symbol, declared)))
            {
                return false;
            }

            // Last, as the costliest: a method called elsewhere too is not this program's to retype,
            // unless every caller in the solution is seen and can take it.
            // Without the solution in view, only a method of the program's own project whose one call
            // in all of it is this one.
            if (!SolutionWide &&
                !(SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, model.Compilation.Assembly) && depth == 0 && CallsInCompilation(method) == 1))
            {
                return false;
            }

            if (!(IsEditable(method.ContainingAssembly) && depth == 0 && CallsOf(method, declaration.SyntaxTree) == 1) &&
                !CallersAccept(method, own, index))
            {
                return false;
            }

            retyped.AddRange(edits.Where(edit => !retyped.Contains(edit)));
            return true;
        }

        /// <summary>What a method gives: its return type, or, of an async one, what its task has.</summary>
        private static ITypeSymbol ReturnedType(IMethodSymbol method) =>
            method is { IsAsync: true, ReturnType: INamedTypeSymbol { Name: "Task" or "ValueTask", IsGenericType: true, ContainingNamespace.Name: "Tasks" } task } ? task.TypeArguments[0] : method.ReturnType;

        /// <summary>For a use of the builder's configuration that moves: the parameters to be written <c>IConfigurationManager</c>.</summary>
        private readonly Dictionary<ExpressionSyntax, List<(SyntaxTree Tree, SyntaxNode Node, string Text)>> _configurationParameters = [];

        /// <summary>
        /// Whether what takes the builder's configuration here can take the module's, an <c>IConfigurationManager</c>: all but a parameter of
        /// the class <c>ConfigurationManager</c>. A method of the solution's that reads it as any configuration gets the interface
        /// (EcommerceDDD's AddMarten: seven modules did not compile); one of a package's, or without the solution in view, does not.
        /// </summary>
        private bool TakenAsInterface(ExpressionSyntax configuration)
        {
            if (PassedTo(configuration, model) is not ({ } method, { } parameter) || !IsConfigurationManager(parameter.Type))
            {
                return true;
            }

            var edits = new List<(SyntaxTree Tree, SyntaxNode Node, string Text)>();
            if (!SolutionWide || !AsInterface(method, parameter, edits, depth: 0))
            {
                return false;
            }

            _configurationParameters[configuration] = edits;
            return true;
        }

        private static bool IsConfigurationManager(ITypeSymbol type) =>
            type is INamedTypeSymbol { Name: "ConfigurationManager", TypeKind: TypeKind.Class, ContainingNamespace: { } space } && space.ToDisplayString() == "Microsoft.Extensions.Configuration";

        /// <summary>A static method's <c>ConfigurationManager</c> parameter as an <c>IConfigurationManager</c>, when nothing it does with it needs the class.</summary>
        private bool AsInterface(IMethodSymbol called, IParameterSymbol parameter, List<(SyntaxTree Tree, SyntaxNode Node, string Text)> edits, int depth)
        {
            var method = (called.ReducedFrom ?? called).OriginalDefinition;
            if (depth > 3 || !method.IsStatic || !IsSolution(method.ContainingAssembly) ||
                OnlyDeclaration(method) is not (MethodDeclarationSyntax declaration, { } methodModel) ||
                parameter.Ordinal >= declaration.ParameterList.Parameters.Count ||
                declaration.ParameterList.Parameters[parameter.Ordinal] is not { Type: { } typeSyntax } written ||
                !typeSyntax.ToString().TrimEnd('?').EndsWith("ConfigurationManager", StringComparison.Ordinal) ||
                methodModel.Compilation.GetTypeByMetadataName("Microsoft.Extensions.Configuration.IConfigurationManager") is not { } manager ||
                methodModel.GetDeclaredSymbol(written, cancellationToken) is not { } declared ||
                method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>().Any(other =>
                    other.Parameters.Length == method.Parameters.Length && SymbolEqualityComparer.Default.Equals(other.Parameters[parameter.Ordinal].Type, manager)))
            {
                return false;
            }

            var edit = (declaration.SyntaxTree, (SyntaxNode)typeSyntax, typeSyntax.ToString().Replace("ConfigurationManager", "IConfigurationManager"));
            if (edits.Contains(edit))
            {
                return true;
            }

            edits.Add(edit);
            foreach (var name in declaration.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (name.Identifier.ValueText != declared.Name || !SymbolEqualityComparer.Default.Equals(methodModel.GetSymbolInfo(name, cancellationToken).Symbol, declared))
                {
                    continue;
                }

                if (PassedTo(name, methodModel) is ({ } next, { } nextParameter))
                {
                    if (IsConfigurationManager(nextParameter.Type)
                            ? AsInterface(next, nextParameter, edits, depth + 1)
                            : nextParameter.Type.SpecialType == SpecialType.System_Object || SymbolEqualityComparer.Default.Equals(nextParameter.Type, manager) ||
                              manager.AllInterfaces.Any(@interface => SymbolEqualityComparer.Default.Equals(@interface, nextParameter.Type)))
                    {
                        continue;
                    }

                    return false;
                }

                var reads = name.Parent switch
                {
                    ElementAccessExpressionSyntax element => element.Expression == name,
                    MemberAccessExpressionSyntax access => access.Expression == name && access.Name.Identifier.ValueText is "GetSection" or "GetChildren" or "GetReloadToken" or "Sources" or "Properties",
                    BinaryExpressionSyntax compared => compared.IsKind(SyntaxKind.EqualsExpression) || compared.IsKind(SyntaxKind.NotEqualsExpression),
                    IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax or UnaryPatternSyntax { Pattern: ConstantPatternSyntax } } => true,
                    ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } } => true,
                    _ => false,
                };
                if (!reads)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>How many times a method of the program's project is called anywhere in it.</summary>
        private int CallsInCompilation(IMethodSymbol method)
        {
            var count = 0;
            foreach (var tree in model.Compilation.SyntaxTrees)
            {
                if (!tree.GetRoot(cancellationToken).DescendantTokens().Any(token => token.ValueText == method.Name))
                {
                    continue;
                }

                var treeModel = tree == model.SyntaxTree ? model : model.Compilation.GetSemanticModel(tree);
                foreach (var name in tree.GetRoot(cancellationToken).DescendantNodes().OfType<SimpleNameSyntax>().Where(name => name.Identifier.ValueText == method.Name))
                {
                    if (treeModel.GetSymbolInfo(name, cancellationToken).Symbol is IMethodSymbol bound &&
                        SymbolEqualityComparer.Default.Equals((bound.ReducedFrom ?? bound).OriginalDefinition, method.OriginalDefinition) &&
                        !(name.Parent is MethodDeclarationSyntax))
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        /// <summary>The method and parameter an identifier is passed to, as a receiver or an argument.</summary>
        private (IMethodSymbol? Method, IParameterSymbol? Parameter) PassedTo(ExpressionSyntax name, SemanticModel methodModel)
        {
            if (name.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax receiving } receiver && receiver.Expression == name &&
                methodModel.GetSymbolInfo(receiving, cancellationToken).Symbol is IMethodSymbol { ReducedFrom: { } extension } reduced)
            {
                return (reduced, extension.Parameters.FirstOrDefault());
            }

            if (name.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } } argument &&
                methodModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol target)
            {
                var unreduced = target.ReducedFrom ?? target;
                return (target, ParameterOf(unreduced, invocation, argument, offset: target.ReducedFrom is null ? 0 : 1));
            }

            return (null, null);
        }

        /// <summary>
        /// Whether every call of a method in the solution still compiles and means the same once the
        /// parameter at <paramref name="index"/> is an <c>IHost</c>: each passes something that is
        /// one, none uses a result that becomes one, and no overload takes a host already.
        /// </summary>
        private bool CallersAccept(IMethodSymbol method, IMethodSymbol own, int index)
        {
            if (Callers?.Invoke(method) is not { } callers || types.Host is null)
            {
                return false;
            }

            if (method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>().Any(other =>
                    !SymbolEqualityComparer.Default.Equals(other.OriginalDefinition, method.OriginalDefinition) &&
                    other.Parameters.Length == method.Parameters.Length &&
                    SymbolEqualityComparer.Default.Equals(other.Parameters[index].Type, types.Host)))
            {
                return false;
            }

            var returnsIt = SymbolEqualityComparer.Default.Equals(ReturnedType(own), own.Parameters[index].Type);
            foreach (var (node, callerModel) in callers)
            {
                var invocation = node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
                if (invocation is null || callerModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol bound ||
                    !SymbolEqualityComparer.Default.Equals((bound.ReducedFrom ?? bound).OriginalDefinition, method.OriginalDefinition))
                {
                    // A method group, a nameof: what it would mean as an IHost is not this to tell.
                    return false;
                }

                var passed = bound.ReducedFrom is not null && index == 0
                    ? (invocation.Expression as MemberAccessExpressionSyntax)?.Expression
                    : invocation.ArgumentList.Arguments.FirstOrDefault(argument =>
                        ParameterOf(bound.ReducedFrom ?? bound, invocation, argument, offset: bound.ReducedFrom is null ? 0 : 1)?.Ordinal == index)?.Expression;
                if (passed is null ||
                    callerModel.GetTypeInfo(passed, cancellationToken).Type is not { } passedType ||
                    !(SymbolEqualityComparer.Default.Equals(passedType, types.Host) || passedType.AllInterfaces.Any(@interface => SymbolEqualityComparer.Default.Equals(@interface, types.Host))))
                {
                    return false;
                }

                if (returnsIt && !Discarded(invocation))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>A call whose result nothing reads: a statement of its own, awaited or not.</summary>
        private static bool Discarded(InvocationExpressionSyntax invocation)
        {
            SyntaxNode node = invocation;
            while (node.Parent is AwaitExpressionSyntax or ParenthesizedExpressionSyntax ||
                   (node.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" or "GetAwaiter" or "GetResult" or "Wait" } &&
                    node.Parent.Parent is InvocationExpressionSyntax))
            {
                node = node.Parent is MemberAccessExpressionSyntax ? node.Parent.Parent! : node.Parent;
            }

            return node.Parent is ExpressionStatementSyntax;
        }

        /// <summary>
        /// Whether the rest of a startup statement has a counterpart in the module's startup
        /// work: no local of the program's but the application, nothing private of the program,
        /// nothing that knows its caller; the executing assembly named by the module's type.
        /// </summary>
        private bool Movable(StatementSyntax statement, Scope scope, Dictionary<SyntaxNode, ModuleRewrite> rewrites)
        {
            if (CallsWithCallerInfo(statement, model, cancellationToken))
            {
                return false;
            }

            foreach (var name in statement.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.Parent is NameColonSyntax || rewrites.Keys.Any(key => key.Span.Contains(name.Span)))
                {
                    continue;
                }

                if (model.GetSymbolInfo(name, cancellationToken).Symbol is not { } symbol)
                {
                    if (name.Identifier.Text == "nameof" || name is IdentifierNameSyntax { IsVar: true })
                    {
                        continue;
                    }

                    return false;
                }

                switch (LocationDependenceOf(symbol))
                {
                    case LocationDependence.CallerInfo:
                        return false;
                    case LocationDependence.ExecutingAssembly when name.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax executing }:
                        rewrites[executing] = ModuleRewrite.ModuleAssembly;
                        continue;
                }

                switch (symbol)
                {
                    case ILocalSymbol local when SymbolEqualityComparer.Default.Equals(local, scope.App):
                        continue;
                    case ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or IMethodSymbol { MethodKind: MethodKind.LocalFunction }:
                        if (!DeclaredWithin(symbol, statement))
                        {
                            return false;
                        }

                        continue;
                    case INamespaceSymbol:
                        continue;
                    default:
                        if (IsWithin(symbol as INamedTypeSymbol ?? symbol.ContainingType, scope.Enclosing) && !Reachable(symbol))
                        {
                            return false;
                        }

                        continue;
                }
            }

            return true;
        }

        /// <summary>The name of a call's optional <c>CancellationToken</c> parameter it is not given.</summary>
        private static string? UnsuppliedToken(IMethodSymbol method, InvocationExpressionSyntax call)
        {
            var parameters = method.Parameters;
            var arguments = call.ArgumentList.Arguments;
            for (var i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                if (parameter.Type is not INamedTypeSymbol { Name: "CancellationToken", ContainingNamespace: { Name: "Threading", ContainingNamespace.Name: "System" } } ||
                    !parameter.IsOptional)
                {
                    continue;
                }

                var supplied = arguments.Any(argument => argument.NameColon?.Name.Identifier.Text == parameter.Name) ||
                    (i < arguments.Count && arguments[i].NameColon is null);
                return supplied ? null : parameter.Name;
            }

            return null;
        }
    }
}
