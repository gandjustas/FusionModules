using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FusionModules.Analyzers;

/// <summary>
/// What a module records about itself (<see cref="ModuleRecordsGenerator"/>): how a registration is
/// written into the module's assembly attributes, and read back from them by the host's build.
/// </summary>
/// <remarks>
/// Matched by name and namespace rather than by type: each module declares the attribute in a
/// namespace of its own.
/// </remarks>
internal static class ModuleRecords
{
    /// <summary>
    /// One service a module's code registers. The display names are for the message; the
    /// identities, which carry assembly names, are what is compared: two modules may each declare an
    /// internal <c>Shop.IChecker</c>, and those are two services. Not readonly: that needs
    /// <c>IsExternalInit</c>, which netstandard2.0 lacks.
    /// </summary>
    /// <remarks>
    /// <see cref="Via"/> is the method the registration is written in, by its documentation id, when
    /// that is a method a caller reaches it through: a library's extension method (eShop's
    /// <c>AddIntegrationEventLog</c>), which a module's call names (<see cref="Call"/>). Empty where
    /// it is written in no method. A module's own registrations count wherever they are written; a
    /// library's, only through a module's call.
    /// </remarks>
    public record struct Registration(string Service, string ServiceIdentity, string Implementation, string ImplementationIdentity, string Spellings, string Via = "")
    {
        /// <summary>The attribute's constructor parameters, in the order <see cref="Arguments"/> writes them and <see cref="Read"/> reads them.</summary>
        public const string Parameters = "string service, string serviceIdentity, string implementation, string implementationIdentity, string spellings, string via";

        /// <summary>The attribute's constructor arguments, as C# literals.</summary>
        public readonly string Arguments() =>
            string.Join(", ", new[] { Service, ServiceIdentity, Implementation, ImplementationIdentity, Spellings, Via }.Select(value => SymbolDisplay.FormatLiteral(value, quote: true)));

        /// <summary>The registration an attribute records, or null when it is not one of ours. A module built by 0.4 records five arguments, no method.</summary>
        public static Registration? Read(AttributeData attribute) =>
            attribute.AttributeClass is { } type &&
            type.Name == ModuleRecordsGenerator.RegistrationAttributeName &&
            type.ContainingNamespace?.ContainingNamespace?.ToDisplayString() == ModuleRecordsGenerator.AttributeNamespace &&
            attribute.ConstructorArguments is { Length: 5 or 6 } arguments &&
            arguments.All(argument => argument.Value is string)
                ? new Registration((string)arguments[0].Value!, (string)arguments[1].Value!, (string)arguments[2].Value!, (string)arguments[3].Value!, (string)arguments[4].Value!,
                    arguments.Length > 5 ? (string)arguments[5].Value! : "")
                : null;
    }

    /// <summary>
    /// A call of the assembly's code — from the method <see cref="From"/> (its documentation id, empty
    /// outside a method) — of a method that takes the service collection or the application builder,
    /// declared in <see cref="ToAssembly"/>: how the host's build follows a module into a library's
    /// extension method, which records the registrations written in it (MOD0014).
    /// </summary>
    public record struct Call(string From, string To, string ToAssembly)
    {
        /// <summary>The attribute's constructor parameters.</summary>
        public const string Parameters = "string from, string to, string toAssembly";

        /// <summary>The attribute's constructor arguments, as C# literals.</summary>
        public readonly string Arguments() =>
            string.Join(", ", new[] { From, To, ToAssembly }.Select(value => SymbolDisplay.FormatLiteral(value, quote: true)));

        /// <summary>The call an attribute records, or null when it is not one of ours.</summary>
        public static Call? Read(AttributeData attribute) =>
            attribute.AttributeClass is { } type &&
            type.Name == ModuleRecordsGenerator.CallAttributeName &&
            type.ContainingNamespace?.ContainingNamespace?.ToDisplayString() == ModuleRecordsGenerator.AttributeNamespace &&
            attribute.ConstructorArguments is { Length: 3 } arguments &&
            arguments.All(argument => argument.Value is string)
                ? new Call((string)arguments[0].Value!, (string)arguments[1].Value!, (string)arguments[2].Value!)
                : null;
    }

    /// <summary>
    /// A table the module's code maps, and the entity it maps there (MOD0017). The table is compared
    /// as <see cref="TableKey"/>; the entity, when the mapping names one, by its identity, which
    /// carries the assembly: two modules' own internal <c>Shop.Note</c> are two entities. An owned
    /// type's table, a table an entity is split into and a builder of no particular type name no
    /// entity, and leave the last three empty.
    /// </summary>
    public record struct OwnedTable(string Schema, string Table, string Entity, string EntityIdentity, string Spellings)
    {
        /// <summary>The attribute's constructor parameters, in the order <see cref="Arguments"/> writes them and <see cref="Read"/> reads them.</summary>
        public const string Parameters = "string schema, string table, string entity, string entityIdentity, string entitySpellings";

        /// <summary>The table as a reader writes it: <c>Sales.Orders</c>, or <c>Orders</c> without a schema.</summary>
        public readonly string TableName => Schema.Length == 0 ? Table : Schema + "." + Table;

        /// <summary>
        /// What tables are compared by: the name with its schema, without regard to case — SQL Server
        /// and SQLite compare them so by default, and on PostgreSQL two names that differ only in case
        /// are a trap of their own. A table without a schema is not the table of a named schema: which
        /// schema it ends up in depends on the provider and on <c>HasDefaultSchema</c>.
        /// </summary>
        public readonly string TableKey => TableName.ToUpperInvariant();

        /// <summary>The attribute's constructor arguments, as C# literals.</summary>
        public readonly string Arguments() =>
            string.Join(", ", new[] { Schema, Table, Entity, EntityIdentity, Spellings }.Select(value => SymbolDisplay.FormatLiteral(value, quote: true)));

        /// <summary>The mapping an attribute records, or null when it is not one of ours.</summary>
        public static OwnedTable? Read(AttributeData attribute) =>
            attribute.AttributeClass is { } type &&
            type.Name == ModuleRecordsGenerator.TableAttributeName &&
            type.ContainingNamespace?.ContainingNamespace?.ToDisplayString() == ModuleRecordsGenerator.AttributeNamespace &&
            attribute.ConstructorArguments is { Length: 5 } arguments &&
            arguments.All(argument => argument.Value is string)
                ? new OwnedTable((string)arguments[0].Value!, (string)arguments[1].Value!, (string)arguments[2].Value!, (string)arguments[3].Value!, (string)arguments[4].Value!)
                : null;
    }

    /// <summary>The tables the module's code maps.</summary>
    public static IEnumerable<(string Module, OwnedTable Table)> OwnedTables(IAssemblySymbol module) =>
        module.GetAttributes()
            .Select(OwnedTable.Read)
            .Where(table => table is not null)
            .Select(table => (module.Name, table!.Value));

    /// <summary>
    /// The services the module's code registers: its own, wherever written, and what the methods of
    /// the solution's libraries it calls register — followed call by call, through each library's
    /// records, among the assemblies the host references (<paramref name="assemblies"/>).
    /// </summary>
    public static IEnumerable<(string Module, Registration Registration)> Registrations(IAssemblySymbol module, IReadOnlyDictionary<string, IAssemblySymbol>? assemblies = null)
    {
        var own = module.GetAttributes().Select(Registration.Read).Where(registration => registration is not null).Select(registration => registration!.Value).ToList();
        var found = new List<Registration>(own);
        if (assemblies is not null)
        {
            var visited = new HashSet<(string, string)>();
            var pending = new Queue<Call>(Calls(module));
            while (pending.Count > 0)
            {
                var call = pending.Dequeue();
                if (!visited.Add((call.ToAssembly, call.To)) || !assemblies.TryGetValue(call.ToAssembly, out var callee))
                {
                    continue;
                }

                found.AddRange(callee.GetAttributes().Select(Registration.Read).Where(registration => registration is { } recorded && recorded.Via == call.To).Select(registration => registration!.Value));
                foreach (var next in Calls(callee).Where(next => next.From == call.To))
                {
                    pending.Enqueue(next);
                }
            }
        }

        return found
            .GroupBy(registration => (registration.ServiceIdentity, registration.ImplementationIdentity))
            .Select(group => (module.Name, group.First()));
    }

    /// <summary>The calls an assembly's records name.</summary>
    public static IEnumerable<Call> Calls(IAssemblySymbol assembly) =>
        assembly.GetAttributes().Select(Call.Read).Where(call => call is not null).Select(call => call!.Value);
}
