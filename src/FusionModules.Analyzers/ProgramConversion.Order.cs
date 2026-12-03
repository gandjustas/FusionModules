using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Analyzers;

/// <summary>
/// The order with what stays, read from the sources (R1.09): a registration of someone else's
/// contract may move although a registration before it stays, when what stays is the solution's
/// own code and registers none of those contracts. A package's call, or code whose source is not in
/// view, may register anything: it keeps the registration after it, as in 0.4.1.
/// </summary>
internal static partial class ProgramConversion
{
    private sealed partial class Analysis
    {
        /// <summary>Someone else's contracts a call registers, by name: an own method's, from its body; a plain <c>AddXxx&lt;TService, …&gt;</c>'s, its service.</summary>
        private IEnumerable<string> ContractsOf(IMethodSymbol called, InvocationExpressionSyntax call, SemanticModel callModel)
        {
            if (isOwn(called.ContainingAssembly))
            {
                return _contracts.TryGetValue((called.ReducedFrom ?? called).OriginalDefinition, out var known) ? known : [with(global::System.StringComparer.Ordinal)];
            }

            return RegisteredService(called, call, callModel) is { } service && !NamesOwnType(service)
                ? [Contract(service)]
                : [];
        }

        private static string Contract(ITypeSymbol type) => type.OriginalDefinition.ToDisplayString();

        /// <summary>
        /// The hosted services' start order, as a contract: a registration that adds one must not
        /// move ahead of a hosted service the program keeps registering before it.
        /// </summary>
        private const string HostedServices = "Microsoft.Extensions.Hosting.IHostedService";

        private static readonly HashSet<string> HostedOnly = new(StringComparer.Ordinal) { HostedServices };

        /// <summary>
        /// Whether a call adds a hosted service: a method whose type parameter must be one
        /// (<c>AddHostedService&lt;T&gt;</c>), an own method whose body does, or the solution's
        /// method whose source does. A package's is taken not to: it cannot be read.
        /// </summary>
        private bool AddsHostedService(IMethodSymbol called)
        {
            var definition = (called.ReducedFrom ?? called).OriginalDefinition;
            if (ConstrainedTo(definition, HostedOnly))
            {
                return true;
            }

            if (isOwn(called.ContainingAssembly))
            {
                return _contracts.TryGetValue(definition, out var known) && known.Contains(HostedServices);
            }

            return IsSolution(called.ContainingAssembly) && Names(called, HostedOnly, depth: 0) == true;
        }

        /// <summary>
        /// Whether a type parameter of the method must be one of the contracts. Asked of every call
        /// of a body, so the names are compared before any is spelled out in full.
        /// </summary>
        private static bool ConstrainedTo(IMethodSymbol method, HashSet<string> contracts)
        {
            if (method.TypeParameters.IsEmpty)
            {
                return false;
            }

            foreach (var parameter in method.TypeParameters)
            {
                foreach (var constraint in parameter.ConstraintTypes)
                {
                    if (contracts.Any(contract => contract.EndsWith("." + constraint.Name, StringComparison.Ordinal)) &&
                        contracts.Contains(Contract(constraint)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Whether a statement that stays may register one of the contracts: not when every call of
        /// it is the solution's own code whose source, read four levels deep, names none of them.
        /// </summary>
        private bool MayRegister(Entry entry, HashSet<string> contracts)
        {
            if (contracts.Count == 0 || entry.Chain is not (_, var calls))
            {
                return true;
            }

            foreach (var call in calls)
            {
                if (call.Invocation is not { } invocation)
                {
                    continue;
                }

                if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol called)
                {
                    return true;
                }

                if (!IsSolution(called.ContainingAssembly))
                {
                    // A package's call may register any contract; the start order of the
                    // application's hosted services is taken to be the solution's alone.
                    if (contracts.Any(contract => contract != HostedServices) || ConstrainedTo((called.ReducedFrom ?? called).OriginalDefinition, contracts))
                    {
                        return true;
                    }

                    continue;
                }

                if (Names(called, contracts, depth: 0) != false)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether a method's source names one of the contracts, itself or through the solution's methods it calls; null when its source is not in view.</summary>
        private bool? Names(IMethodSymbol method, HashSet<string> contracts, int depth)
        {
            var declarations = Declarations((method.ReducedFrom ?? method).OriginalDefinition);
            if (declarations.Count == 0)
            {
                return null;
            }

            foreach (var (declaration, declarationModel) in declarations)
            {
                foreach (var name in declaration.DescendantNodes().OfType<SimpleNameSyntax>())
                {
                    switch (declarationModel.GetSymbolInfo(name, cancellationToken).Symbol)
                    {
                        case INamedTypeSymbol type when contracts.Contains(Contract(type)):
                            return true;
                        case IMethodSymbol constrained when ConstrainedTo((constrained.ReducedFrom ?? constrained).OriginalDefinition, contracts):
                            return true;
                        case IMethodSymbol called when name.Parent is MemberAccessExpressionSyntax or InvocationExpressionSyntax &&
                                                       IsSolution(called.ContainingAssembly) &&
                                                       !SymbolEqualityComparer.Default.Equals((called.ReducedFrom ?? called).OriginalDefinition, (method.ReducedFrom ?? method).OriginalDefinition):
                            if (depth >= 4 || Names(called, contracts, depth + 1) != false)
                            {
                                return true;
                            }

                            break;
                    }
                }
            }

            return false;
        }
    }
}
