namespace FusionModules.Tool;

/// <summary>What a node of the code graph is.</summary>
internal enum NodeKind
{
    Type,
    Method,
    Constructor,
    Property,
    Field,
    Event,

    /// <summary>A lambda a minimal API maps as a handler: an entry of its own, apart from the method it is written in.</summary>
    Handler,
}

/// <summary>
/// What a member is to cohesion (LCOM4, TCC, LCC): a method — a method, an operator, a mapped handler,
/// a property or an event written with code — or state — a field, an auto-property, a field-like
/// event, a primary constructor's captured parameter. Constructors, constants and types are neither.
/// </summary>
internal enum CohesionRole
{
    None,
    Method,
    State,
}

/// <summary>A member of a source type, or the type itself (for what only names it: a variable, a return).</summary>
internal sealed class CodeNode
{
    public required string Id { get; init; }

    public required NodeKind Kind { get; init; }

    /// <summary>A type's name with its namespace and type parameters; a member's is its type's, a dot, and its own.</summary>
    public required string Name { get; init; }

    /// <summary>The type that declares it; itself for a type.</summary>
    public required int Type { get; init; }

    /// <summary>The top-level type it lives in — the forest's leaf: a nested type is part of its container.</summary>
    public required int Top { get; init; }

    public required string Project { get; init; }

    /// <summary>The file of its top-level type, as the project shows it.</summary>
    public required string File { get; init; }

    /// <summary>
    /// Written by a generator or the build, with no file of an author behind it: a type's top-level type is declared in generated files only. A Razor component
    /// is not: it comes from a <c>.razor</c> file, which is where the report shows it.
    /// </summary>
    public bool Generated { get; init; }

    /// <summary>
    /// A member declared in a generated file of a type that has a part written by hand too (<see cref="Generated"/> is false for the type):
    /// what a generator gave to the author's class. It is in the graph, and links go through it, but it is not one of the author's methods:
    /// cohesion counts the author's, and a generated member only holds them together.
    /// </summary>
    public bool GeneratedMember { get; init; }

    /// <summary>Where it is itself declared (a partial type's part), and the line.</summary>
    public string? DeclaredIn { get; init; }

    public int Line { get; init; }

    public bool IsStatic { get; init; }

    /// <summary>A method that puts an application together, by what it takes (<see cref="CodeFacts.PutsTogether"/>).</summary>
    public bool PutsTogether { get; init; }

    /// <summary>Where the application is entered, when it is here: endpoint, page, hub, grpc, hosted, event, middleware, filter, ….</summary>
    public string? Entry { get; set; }

    public CohesionRole Role { get; init; }

    /// <summary>A method with no code: abstract, an interface's, extern, or an empty body.</summary>
    public bool IsEmpty { get; init; }

    /// <summary>Not private; or it implements an interface's member or overrides one.</summary>
    public bool IsVisible { get; set; }

    /// <summary>Public, in a type that is public itself and in everything it is nested in: what another assembly can name.</summary>
    public bool IsPublicApi { get; init; }

    /// <summary>For a type: an interface or an abstract class.</summary>
    public bool IsContract { get; init; }

    /// <summary>For a type: an interface.</summary>
    public bool IsInterface { get; init; }

    /// <summary>The member's own name, without its type's.</summary>
    public string Member => Kind == NodeKind.Type ? Name : Name[(Name.LastIndexOf(Kind == NodeKind.Handler ? " → " : ".", StringComparison.Ordinal) + (Kind == NodeKind.Handler ? 3 : 1))..];
}

/// <summary>A project the graph was read from.</summary>
internal sealed record CodeProject(string Name, string Path, string AssemblyName, List<string> References, bool IsModule)
{
    /// <summary>Those of <see cref="References"/> the compiler does not get: an analyzer, a project built first for its output.</summary>
    public IReadOnlySet<string> BuildOnly { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>
/// The code as <c>evaluate</c> measures it: member to member (a call, a read or a write, a
/// construction, an operator, an attribute) and member to type (a variable's, a parameter's, a
/// return's, a cast, a pattern, a generic argument, typeof). What implements an interface, abstract
/// or virtual member is kept apart from the links: a call to one is resolved when the graph is
/// walked — to what the container registers, or to every implementation.
/// </summary>
internal sealed class CodeGraph
{
    public const int MaxSites = 5;

    private readonly Dictionary<string, int> index = new(StringComparer.Ordinal);

    public List<CodeNode> Nodes { get; } = [];

    /// <summary>Directed, counted: every use is one.</summary>
    public Dictionary<(int From, int To), int> Links { get; } = [];

    /// <summary>Where a link is written: the first few lines, in the file of the member it comes from.</summary>
    public Dictionary<(int From, int To), List<int>> Sites { get; } = [];

    /// <summary>For an interface, abstract or virtual member: what implements or overrides it, and the type each does it for.</summary>
    public Dictionary<int, List<(int Member, int Type)>> Implementations { get; } = [];

    /// <summary>For a type: what runs once there is an instance — its constructors, and what the framework calls on it.</summary>
    public Dictionary<int, List<int>> OnConstruction { get; } = [];

    /// <summary>Each project's Main (or the top-level statements'), by project name.</summary>
    public Dictionary<string, int> Mains { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, CodeProject> Projects { get; } = new(StringComparer.Ordinal);

    /// <summary>What event handlers take: the contract between a publisher and its handlers.</summary>
    public HashSet<int> Messages { get; } = [];

    /// <summary>A context's <c>DbSet&lt;E&gt;</c> properties: (context type, entity type).</summary>
    public List<(int Context, int Entity)> EntitySets { get; } = [];

    /// <summary>A type implementing <c>IEntityTypeConfiguration&lt;E&gt;</c>: (configuration type, entity type).</summary>
    public List<(int Configuration, int Entity)> EntityConfigurations { get; } = [];

    /// <summary>The <c>DbSet&lt;E&gt;</c> properties of the solution's types, contexts and their interfaces: property to entity type.</summary>
    public Dictionary<int, int> EntitySetProperties { get; } = [];

    /// <summary>A member that takes an entity from any context by its type, <c>db.Set&lt;E&gt;()</c>: (member, entity type, line). The context's model has it only if someone configures it.</summary>
    public List<(int From, int Entity, int Line)> EntityUses { get; } = [];

    /// <summary>The solution's types the container is asked for: by a constructor's parameter, a mapped handler's, <c>[FromServices]</c>, <c>[Inject]</c>, <c>GetRequiredService&lt;T&gt;()</c>.</summary>
    public List<ServiceTaken> ServicesTaken { get; } = [];

    /// <summary>The registrations the source has, each where it is written.</summary>
    public List<ServiceRegistration> Registrations { get; } = [];

    /// <summary>A call that registers what it finds in assemblies (Scrutor's <c>Scan</c>): what has no registration of its own may still have one.</summary>
    public bool ScansForServices { get; set; }

    /// <summary>A member that puts an entity in a model by hand, <c>modelBuilder.Entity&lt;E&gt;()</c>: (member, entity type).</summary>
    public List<(int From, int Entity)> EntityMappings { get; } = [];

    /// <summary>A member that says where an entity is stored, <c>ToTable("…")</c>, <c>ToView</c>, <c>ToSqlQuery</c>, <c>ToFunction</c>: (member, entity type).</summary>
    public List<(int From, int Entity)> EntityTables { get; } = [];

    /// <summary>The entities that name their table themselves, by <c>[Table]</c>.</summary>
    public HashSet<int> TabledEntities { get; } = [];

    /// <summary>The solution's DbContext classes.</summary>
    public HashSet<int> Contexts { get; } = [];

    /// <summary>Calls that register what an assembly holds: a move of such a type out of it needs the same call in its new assembly.</summary>
    public List<AssemblyScan> Scans { get; } = [];

    /// <summary>The request types of a mediator, with the handler method each is sent to.</summary>
    public List<(int Request, int Handler)> RequestHandlers { get; } = [];

    public int GeneratedFiles { get; set; }

    public int Count => Nodes.Count;

    public CodeNode this[int node] => Nodes[node];

    public int? Find(string id) => index.TryGetValue(id, out var node) ? node : null;

    public int Add(string id, Func<int, CodeNode> create)
    {
        if (index.TryGetValue(id, out var existing))
        {
            return existing;
        }

        var node = Nodes.Count;
        index[id] = node;
        Nodes.Add(create(node));
        return node;
    }

    public void Link(int from, int to, int line = 0)
    {
        if (from == to)
        {
            return;
        }

        Links.AddTo((from, to), 1);
        if (line > 0)
        {
            var lines = Sites.GetOrNew((from, to));

            if (lines.Count < MaxSites && !lines.Contains(line))
            {
                lines.Add(line);
            }
        }
    }

    public void Implements(int member, int implementation, int type) => AddOnce(Implementations, member, (implementation, type));

    public void RunsOnConstruction(int type, int member) => AddOnce(OnConstruction, type, member);

    private static void AddOnce<T>(Dictionary<int, List<T>> map, int key, T value)
    {
        var list = map.GetOrNew(key);

        if (!list.Contains(value))
        {
            list.Add(value);
        }
    }

    /// <summary>A type name as the source and an inventory can both be compared: no generic arguments, <c>.</c> for nesting.</summary>
    public static string Normalize(string name)
    {
        var generic = name.IndexOf('<', StringComparison.Ordinal);
        return (generic > 0 ? name[..generic] : name).Replace('+', '.');
    }

    /// <summary>The types by normalized name: several when two assemblies declare one name.</summary>
    public Dictionary<string, List<int>> TypesByName()
    {
        var types = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var node = 0; node < Nodes.Count; node++)
        {
            if (Nodes[node].Kind != NodeKind.Type)
            {
                continue;
            }

            var name = Normalize(Nodes[node].Name);
            var list = types.GetOrNew(name);

            list.Add(node);
        }

        return types;
    }
}

/// <summary>A type asked of the container.</summary>
/// <param name="By">The constructor, the handler, the method or the property.</param>
/// <param name="HasDefault">The parameter has a default value: the container does without.</param>
internal sealed record ServiceTaken(int By, int Service, int Line, bool HasDefault);

/// <summary>A registration in the container, as the source writes it.</summary>
/// <param name="From">The member it is written in.</param>
/// <param name="Service">What is registered; null when it is no type of the solution's (a hosted service, a framework's interface).</param>
/// <param name="Implementation">The type the container constructs; null for a factory or an instance.</param>
/// <param name="Named">Every type of the solution's the registration names: what a factory constructs too.</param>
internal sealed record ServiceRegistration(int From, int? Service, int? Implementation, List<int> Named, int Line);

/// <summary>
/// A call that registers the types of an assembly — MediatR's RegisterServicesFromAssembly, FluentValidation's
/// AddValidatorsFromAssembly, AutoMapper, EF Core's ApplyConfigurationsFromAssembly, MVC's AddApplicationPart,
/// or a method of the solution handed an assembly. <see cref="Project"/> is the project whose assembly it
/// scans, when the argument says (<c>typeof(T).Assembly</c>, <c>Assembly.GetExecutingAssembly()</c>,
/// <c>…AssemblyContaining&lt;T&gt;</c>); null when it is a parameter or anything else.
/// </summary>
internal sealed record AssemblyScan(int? Owner, string Call, string Kind, string? Project, string File, int Line, string Argument)
{
    /// <summary>A method of the solution's that does the scan: the type it is declared in; empty for a package's.</summary>
    public string Declarer { get; init; } = "";

    /// <summary>The type whose assembly is scanned (<c>typeof(T).Assembly</c>, <c>AssemblyContaining&lt;T&gt;</c>, a local set to one), when the source says.</summary>
    public int? Marker { get; init; }

    /// <summary>The solution's scanning method is private: code in another assembly cannot call it.</summary>
    public bool Private { get; init; }

    /// <summary>The solution's scanning method reads <c>GetExportedTypes()</c>: it sees no internal type.</summary>
    public bool ExportedOnly { get; init; }

    /// <summary>handlers | validators | mappings | entity-configurations | controllers | unknown, from the call's name.</summary>
    public static string KindOf(string call) =>
        call.Contains("Validator", StringComparison.Ordinal) ? "validators"
        : call.Contains("ApplicationPart", StringComparison.Ordinal) ? "controllers"
        : call.Contains("Configurations", StringComparison.Ordinal) ? "entity-configurations"
        : call.Contains("Mapper", StringComparison.Ordinal) || call.Contains("Mapping", StringComparison.Ordinal) || call.Contains("Maps", StringComparison.Ordinal) ? "mappings"
        : call.Contains("Mediat", StringComparison.Ordinal) || call.Contains("ServicesFrom", StringComparison.Ordinal) || call.Contains("Handler", StringComparison.Ordinal) || call.Contains("EventBus", StringComparison.Ordinal) ? "handlers"
        : "unknown";
}
