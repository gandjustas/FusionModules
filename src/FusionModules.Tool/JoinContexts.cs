using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: the DbContexts of the services join takes, after convert took them apart
/// (MOD0016) — the contexts of one database become one context of the host, the way samples/03-modular-data
/// has it. Only what can be proved is merged: a context that is a <c>DbContext</c> with nothing of its own,
/// registered once with options that stand without the module's code, that nothing but its consumers' types
/// names. Any other context stays as it is, and a line names the member, the file or the reason.
/// </summary>
internal sealed partial class Joiner
{
    private const string EfDbContext = "Microsoft.EntityFrameworkCore.DbContext";

    /// <summary>What this run made of the contexts: the host's context, and the ones it stands for.</summary>
    private sealed class MergedContexts
    {
        public required string HostType { get; init; }

        public required string HostSimple { get; init; }

        public required List<(HostInfo Host, ProbeDbContext Context)> Members { get; init; }

        /// <summary>The registrations the host's probe has of its context, taken out of the comparison: declared edits.</summary>
        public List<ProbeService> HostServices { get; } = [];
    }

    private MergedContexts? merged;

    /// <summary>One context of a taken service, and what join found of it in the sources.</summary>
    private sealed class ContextSite(string root, HostInfo host, ProjectInfo project, ProbeDbContext context)
    {
        public HostInfo Host { get; } = host;

        public ProjectInfo Project { get; } = project;

        public ProbeDbContext Context { get; } = context;

        public string Simple { get; } = context.Type[(context.Type.LastIndexOfAny(['.', '+']) + 1)..];

        public string Place => $"{Host.Service}'s {Simple}";

        public string Directory { get; } = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, project.Path)))!;

        // What the sources say of it.
        public string ClassFile { get; set; } = "";

        public ClassDeclarationSyntax Class { get; set; } = null!;

        public List<(string File, int Start, int Length)> Retypes { get; } = [];

        public HashSet<string> MigrationFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> MigrateCalls { get; } = [];

        public string RegistrationFile { get; set; } = "";

        public StatementSyntax Registration { get; set; } = null!;

        public string Parameter { get; set; } = "";

        public ExpressionSyntax Body { get; set; } = null!;

        public bool UsesBuilder { get; set; }

        /// <summary>The options, whatever the lambda's parameter is called: to tell two registrations' apart.</summary>
        public string OptionsKey => Regex.Replace(Regex.Replace(Body.ToString(), $@"\b{Regex.Escape(Parameter)}\b", "options"), @"\s+", " ");
    }

    private sealed class ParsedFile(string text, CompilationUnitSyntax root)
    {
        public string Text { get; } = text;

        public CompilationUnitSyntax Root { get; } = root;
    }

    /// <summary>The database a connection string reaches, where it says so for certain: a server, a port and a database name, or a file's full path.</summary>
    internal static string? DatabaseKey(ProbeDbContext context)
    {
        if (context.ConnectionString is not { Length: > 0 } connection)
        {
            return null;
        }

        // As the compatibility report tells databases apart (Compatibility.DatabaseOf).
        var pairs = Compatibility.ConnectionPairs(connection);
        if (Compatibility.ServerDatabase(pairs) is { } server)
        {
            return server;
        }

        // A file the services all reach by one path; a relative one is each service's own. Linux tells A.db from a.db.
        if (context.Provider?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true && Compatibility.ConnectionValue(pairs, "data source", "filename") is { } file && Path.IsPathRooted(file))
        {
            var path = Path.GetFullPath(file);
            return $"file|{(OperatingSystem.IsLinux() ? path : path.ToLowerInvariant())}";
        }

        return null;
    }

    /// <summary>Whether a source file, by its path from the solution's root, is in a Migrations folder: the folders above the root do not count.</summary>
    internal static bool IsMigrationFile(string relative) =>
        Regex.IsMatch(relative.Replace('\\', '/'), "(?:^|/)Migrations/", RegexOptions.IgnoreCase);

    /// <summary>
    /// The PackageReference of the provider for the host's project when the module's own project file does not have it to copy:
    /// under central package management its version is Directory.Packages.props', and the reference has none (NU1008 otherwise).
    /// </summary>
    internal static string ProviderReference(string provider, string? version, string hostDirectory, string root)
    {
        var central = false;
        for (var directory = hostDirectory; directory is not null && !Path.GetRelativePath(root, directory).StartsWith("..", StringComparison.Ordinal); directory = Path.GetDirectoryName(directory))
        {
            var props = Path.Combine(directory, "Directory.Packages.props");
            if (Files.Exists(props))
            {
                var text = Files.ReadAllText(props);
                central = Regex.IsMatch(text, @"<ManagePackageVersionsCentrally>\s*true\s*</ManagePackageVersionsCentrally>", RegexOptions.IgnoreCase) &&
                          Regex.IsMatch(text, $@"<PackageVersion\s+Include=""{Regex.Escape(provider)}""", RegexOptions.IgnoreCase);
                break;
            }
        }

        return central ? $"""<PackageReference Include="{provider}" />""" : $"""<PackageReference Include="{provider}" Version="{version}" />""";
    }

    /// <summary>
    /// The contexts of the services, merged where they can be proved to be one: the host gets one context over the modules
    /// of one database, and the modules' registrations and typing of their own go. A line for each context left as it is.
    /// </summary>
    internal void MergeContexts(List<(HostInfo Host, ProjectInfo Project)> modules, string hostPath)
    {
        var sites = modules
            .SelectMany(module => (module.Host.Runtime?.DbContexts ?? []).Select(context => new ContextSite(root, module.Host, module.Project, context)))
            .Where(site => site.Context.Error is null)
            .OrderBy(site => site.Host.Service, StringComparer.Ordinal).ThenBy(site => site.Context.Type, StringComparer.Ordinal)
            .ToList();
        if (sites.Count == 0)
        {
            return;
        }

        var leftAs = new List<(ContextSite Site, string Why)>();

        // Same database, same provider: the contexts that can be one.
        var groups = sites
            .Where(site => DatabaseKey(site.Context) is not null)
            .GroupBy(site => $"{site.Context.Provider}|{DatabaseKey(site.Context)}", StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToList();
        foreach (var site in sites.Where(site => groups.All(group => !group.Contains(site))))
        {
            leftAs.Add((site, DatabaseKey(site.Context) is null
                ? "its database is not one join can tell from its connection string (a server, a port and a database name, or the full path of a file)"
                : "no other context of a service join takes reaches its database"));
        }

        if (groups.Count > 0)
        {
            // One DbContext in the container: the first group that can be merged — the largest of them — is the host's; the others are not.
            var mergedGroup = false;
            foreach (var group in groups)
            {
                if (mergedGroup)
                {
                    leftAs.AddRange(group.Select(site => (site, $"it is of another database than the merged group's ({merged!.Members[0].Context.Type}): the host has one DbContext, and one group of contexts is merged into it")));
                }
                else
                {
                    mergedGroup = Merge([.. group], modules, hostPath, leftAs);
                }
            }
        }

        foreach (var (site, why) in leftAs.OrderBy(item => item.Site.Host.Service, StringComparer.Ordinal).ThenBy(item => item.Site.Simple, StringComparer.Ordinal))
        {
            report.Notes.Add($"{site.Place} stays as it is — a context of its service, as with --keep-contexts: {why}");
        }
    }

    private bool Merge(List<ContextSite> group, List<(HostInfo Host, ProjectInfo Project)> modules, string hostPath, List<(ContextSite Site, string Why)> leftAs)
    {
        // The sources: every file that names a context, parsed once.
        var parsed = new Dictionary<string, ParsedFile>(StringComparer.OrdinalIgnoreCase);
        var files = Markers.Sources(root).ToList();
        ParsedFile Parse(string file) =>
            parsed.TryGetValue(file, out var known) ? known : parsed[file] = Parsed(Files.ReadAllText(file));
        static ParsedFile Parsed(string text) => new(text, CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot());

        // One DbContext of the container: any module registering the type itself, of the group or not, leaves no room for the host's.
        if (modules.Select(module => module.Host).Distinct().OrderBy(host => host.Service, StringComparer.Ordinal)
                .FirstOrDefault(host => (host.Runtime?.Services ?? []).Any(service => service.ServiceType == EfDbContext)) is { } owner)
        {
            foreach (var site in group)
            {
                leftAs.Add((site, $"{owner.Service} registers DbContext itself: the host's context would be a second one"));
            }

            return false;
        }

        var members = new List<ContextSite>();
        foreach (var site in group)
        {
            if (Analyze(site, files, Parse) is { } why)
            {
                leftAs.Add((site, why));
            }
            else
            {
                members.Add(site);
            }
        }

        // The options that stand for all of them: the first member's; a member whose options differ is left.
        if (members.Count > 0)
        {
            var key = members[0].OptionsKey;
            foreach (var other in members.Skip(1).Where(other => other.OptionsKey != key).ToList())
            {
                members.Remove(other);
                leftAs.Add((other, $"its options ({Short(other.Body)}) are not those of {members[0].Simple} ({Short(members[0].Body)}): one context has one set of options — {Relative(other.RegistrationFile)}"));
            }
        }

        // A table, or an entity type, that two members map would be mapped twice in the host's model.
        var seen = new Dictionary<string, ContextSite>(StringComparer.Ordinal);
        foreach (var site in members.ToList())
        {
            var clash = EntitiesOf(site).Select(name => (Name: name, Owner: seen.GetValueOrDefault(name))).FirstOrDefault(item => item.Owner is not null);
            if (clash.Owner is not null)
            {
                members.Remove(site);
                leftAs.Add((site, $"{clash.Name.Split(':', 2)[1]} ({(clash.Name.StartsWith("table", StringComparison.Ordinal) ? "table" : "entity type")}) is mapped by {clash.Owner.Simple} of the same database too: in one context it would be one mapping, not two"));
                continue;
            }

            foreach (var name in EntitiesOf(site))
            {
                seen[name] = site;
            }
        }

        if (members.Count < 2)
        {
            foreach (var site in members)
            {
                leftAs.Add((site, "the others of its database could not be merged, and a context alone is not merged"));
            }

            return false;
        }

        if (!Apply(members, hostPath, parsed, files))
        {
            foreach (var site in members)
            {
                leftAs.Add((site, "nothing in the host's files to merge it into (see the line above)"));
            }

            return false;
        }

        return true;
    }

    private static string Short(ExpressionSyntax body)
    {
        var text = Regex.Replace(body.ToString(), @"\s+", " ");
        return text.Length > 60 ? text[..57] + "..." : text;
    }

    /// <summary>The tables and entity types a context's model maps, each as "table:Name" or "entity:Name".</summary>
    private static IEnumerable<string> EntitiesOf(ContextSite site) =>
        (site.Context.Model?.Entities ?? []).SelectMany(entity =>
        {
            var table = Regex.Match(string.Join("\n", entity.Lines), @"Relational:TableName:\s*(\S+)");
            return new[] { $"entity:{entity.Name}", $"table:{(table.Success ? table.Groups[1].Value : entity.Name[(entity.Name.LastIndexOf('.') + 1)..])}" };
        });

    /// <summary>Why a context cannot be merged, or null — and what is to be changed to merge it, kept in the site.</summary>
    private string? Analyze(ContextSite site, List<string> files, Func<string, ParsedFile> parse)
    {
        var simple = site.Simple;
        if (site.Context.Type.Contains('`', StringComparison.Ordinal))
        {
            return "it is a generic type";
        }

        if (site.Context.Provider is null || site.Context.Model is null)
        {
            return $"its {(site.Context.Provider is null ? "provider" : "model")} was not read by the probe{(site.Context.ModelError is { } why ? $" ({why})" : string.Empty)}: nothing would show that the host's context is the same";
        }

        if (site.Context.Pooled || site.Context.Lifetime is not "Scoped")
        {
            return $"it is registered {(site.Context.Pooled ? "pooled" : site.Context.Lifetime?.ToLowerInvariant())}: the host's context is scoped, as AddDbContext makes it";
        }

        if (site.Context.MigrationsAssembly is not null || site.Context.MigrationsHistoryTable is not null)
        {
            return $"its migrations are set apart (assembly {site.Context.MigrationsAssembly ?? "-"}, history table {site.Context.MigrationsHistoryTable ?? "-"}): the host's context has the defaults";
        }

        var classes = new List<(string File, ClassDeclarationSyntax Class)>();
        var uses = new List<(string File, IdentifierNameSyntax Name)>();
        foreach (var file in files)
        {
            var text = Files.ReadAllText(file);
            if (!Regex.IsMatch(text, $@"\b{Regex.Escape(simple)}\b"))
            {
                continue;
            }

            var tree = parse(file).Root;
            classes.AddRange(tree.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(type => type.Identifier.ValueText == simple).Select(type => (file, type)));
            uses.AddRange(tree.DescendantNodes().OfType<IdentifierNameSyntax>().Where(name => name.Identifier.ValueText == simple).Select(name => (file, name)));
        }

        if (classes.Count != 1)
        {
            return classes.Count == 0
                ? "its class is not among the solution's sources"
                : $"several types are named {simple} ({string.Join(", ", classes.Select(item => Relative(item.File)))})";
        }

        var (classFile, type) = classes[0];
        site.ClassFile = classFile;
        site.Class = type;
        if (!Path.GetFullPath(classFile).StartsWith(site.Directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return $"its class is not in the module's project ({Relative(classFile)})";
        }

        if (OwnMember(site) is { } member)
        {
            return member;
        }

        // Every use of the type outside its class.
        foreach (var (file, name) in uses.Where(item => !(item.File == classFile && type.Span.Contains(item.Name.Span))))
        {
            var place = $"{Relative(file)}:{(name.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}";
            if (IsMigrationFile(Relative(file)))
            {
                site.MigrationFiles.Add(file);
                continue;
            }

            var top = name.Parent is NullableTypeSyntax nullable ? (SyntaxNode)nullable : name;
            switch (top.Parent)
            {
                case TypeArgumentListSyntax { Parent: GenericNameSyntax { Identifier.ValueText: "AddDbContext" } generic }:
                    if (site.Registration is not null)
                    {
                        return $"it is registered more than once ({place})";
                    }

                    if (RegistrationOf(site, file, generic) is { } refused)
                    {
                        return refused;
                    }

                    break;
                case TypeArgumentListSyntax { Parent: GenericNameSyntax { Identifier.ValueText: "GetRequiredService" or "GetService" } }:
                case ParameterSyntax parameter when parameter.Type == top:
                case VariableDeclarationSyntax declaration when declaration.Type == top:
                case PropertyDeclarationSyntax property when property.Type == top:
                    site.Retypes.Add((file, top.SpanStart, top.Span.Length));
                    break;
                default:
                    return $"{simple} is named as {Describe(top.Parent)} at {place}, which join does not retype";
            }
        }

        if (site.Registration is null)
        {
            return "its registration is not an AddDbContext<…>(options => …) call of the module's code";
        }

        if (site.Project.PackageReferences.All(package => !string.Equals(package.Id, site.Context.Provider, StringComparison.Ordinal)))
        {
            return $"its project does not reference {site.Context.Provider} itself: the host could not reference the provider as the module does";
        }

        // Where the module migrates.
        foreach (var file in SourceTree.Files(site.Directory))
        {
            var text = parse(file).Text;
            if (!text.Contains("Migrate", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var call in parse(file).Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                         .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Migrate" or "MigrateAsync" }))
            {
                site.MigrateCalls.Add($"{Relative(file)}:{(call.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}");
            }
        }

        return null;
    }

    private static string Describe(SyntaxNode? node) => node switch
    {
        null => "something",
        TypeArgumentListSyntax { Parent: GenericNameSyntax generic } => $"the argument of {generic.Identifier.ValueText}<…>",
        BaseTypeSyntax => "a base type",
        TypeOfExpressionSyntax => "typeof(…)",
        ObjectCreationExpressionSyntax => "new …",
        _ => node.Kind().ToString(),
    };

    /// <summary>A member of the context's class that a DbContext does not have, or one of its constructor and OnModelCreating that is more than MOD0016 leaves.</summary>
    private string? OwnMember(ContextSite site)
    {
        var type = site.Class;
        var simple = site.Simple;
        var place = Relative(site.ClassFile);
        if (type.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            return $"{simple} is partial ({place}): another part may hold what it adds to a DbContext";
        }

        if (type.TypeParameterList is not null || type.AttributeLists.Count > 0)
        {
            return $"{simple} has attributes or type parameters ({place})";
        }

        if (type.BaseList?.Types is not [{ Type: var baseType }] || baseType.ToString() is not ("DbContext" or "Microsoft.EntityFrameworkCore.DbContext"))
        {
            return $"{simple} derives from {type.BaseList?.Types.FirstOrDefault()?.Type.ToString() ?? "nothing"}, not DbContext itself ({place})";
        }

        if (type.ParameterList is { } primary && (primary.Parameters.Count != 1 || primary.Parameters[0].Type?.ToString() != $"DbContextOptions<{simple}>"))
        {
            return $"{simple}'s constructor takes {primary.Parameters.Count.ToString(CultureInfo.InvariantCulture)} parameter(s) besides its options ({place})";
        }

        foreach (var member in type.Members)
        {
            switch (member)
            {
                case ConstructorDeclarationSyntax constructor:
                    if (constructor.ParameterList.Parameters.Count != 1 || constructor.ParameterList.Parameters[0].Type?.ToString() != $"DbContextOptions<{simple}>" ||
                        constructor.Initializer is not { ThisOrBaseKeyword.ValueText: "base", ArgumentList.Arguments.Count: 1 } ||
                        (constructor.Body?.Statements.Count ?? 0) > 0)
                    {
                        return $"{simple}'s constructor does more than pass its options on ({place}:{Line(constructor)}): a constructor with services is not a DbContext's";
                    }

                    break;
                case MethodDeclarationSyntax { Identifier.ValueText: "OnModelCreating", Body: { } body } method when method.ParameterList.Parameters.Count == 1:
                    var builder = method.ParameterList.Parameters[0].Identifier.ValueText;
                    foreach (var statement in body.Statements)
                    {
                        var text = statement.ToString();
                        if (!(text.StartsWith("base.OnModelCreating(", StringComparison.Ordinal) ||
                              text.StartsWith($"{builder}.ApplyConfiguration(", StringComparison.Ordinal) ||
                              text.StartsWith($"{builder}.ApplyConfigurationsFromAssembly(", StringComparison.Ordinal)))
                        {
                            return $"{simple}.OnModelCreating still holds {Short(((ExpressionStatementSyntax?)statement as ExpressionStatementSyntax)?.Expression ?? SyntaxFactory.IdentifierName(text.Split('\n')[0].Trim()))} ({place}:{Line(statement)}): only what a module's configurations do is the host's";
                        }
                    }

                    break;
                default:
                    var name = member switch
                    {
                        MethodDeclarationSyntax method => method.Identifier.ValueText + "()",
                        PropertyDeclarationSyntax property => property.Identifier.ValueText,
                        FieldDeclarationSyntax field => field.Declaration.Variables[0].Identifier.ValueText,
                        _ => member.Kind().ToString(),
                    };
                    return $"{simple} has a member of its own, {name} ({place}:{Line(member)}): a member a plain DbContext does not have, which the host's context would not do";
            }
        }

        return null;
    }

    private static string Line(SyntaxNode node) => (node.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>A registration join can move: <c>builder.Services.AddDbContext&lt;X&gt;(options => …);</c>, its options a lambda of one expression that needs nothing of the module.</summary>
    private string? RegistrationOf(ContextSite site, string file, GenericNameSyntax generic)
    {
        var place = $"{Relative(file)}:{Line(generic)}";
        if (generic.Parent is not MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax invocation } access ||
            access.Expression.ToString() != "builder.Services" || invocation.Parent is not ExpressionStatementSyntax statement)
        {
            return $"it is registered otherwise than as a statement builder.Services.AddDbContext<…>(…) ({place})";
        }

        if (invocation.ArgumentList.Arguments is not [{ NameColon: null, Expression: LambdaExpressionSyntax lambda }] || lambda.ExpressionBody is not { } body ||
            lambda is not (SimpleLambdaExpressionSyntax or ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 }))
        {
            return $"its registration takes more than one option lambda of one expression ({place}): its lifetime, an options action with a block, a service provider";
        }

        var parameter = lambda is SimpleLambdaExpressionSyntax simple ? simple.Parameter : ((ParenthesizedLambdaExpressionSyntax)lambda).ParameterList.Parameters[0];
        var declared = new HashSet<string>(StringComparer.Ordinal) { parameter.Identifier.ValueText };
        declared.UnionWith(body.DescendantNodes().OfType<ParameterSyntax>().Select(item => item.Identifier.ValueText));
        var free = body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Where(name => !(name.Parent is MemberAccessExpressionSyntax member && member.Name == name) && !declared.Contains(name.Identifier.ValueText) &&
                           !(name.Parent is NameColonSyntax) && !(name.Parent is InvocationExpressionSyntax call && call.Expression == name))
            .Select(name => name.Identifier.ValueText).Distinct(StringComparer.Ordinal).ToList();
        if (free.Any(name => name != "builder"))
        {
            return $"its options use {string.Join(", ", free.Where(name => name != "builder"))} of the module's code ({place})";
        }

        site.RegistrationFile = file;
        site.Registration = statement;
        site.Parameter = parameter.Identifier.ValueText;
        site.Body = body;
        site.UsesBuilder = free.Contains("builder");
        return null;
    }

    /// <summary>Makes the edits of the merge; false (nothing changed) where the host has no place for the context.</summary>
    private bool Apply(List<ContextSite> members, string hostPath, Dictionary<string, ParsedFile> parsed, List<string> files)
    {
        var hostDirectory = Path.GetDirectoryName(hostPath)!;
        var programPath = Path.Combine(hostDirectory, "Program.cs");
        if (!Files.Exists(programPath))
        {
            report.Notes.Add($"{Relative(programPath)} is not there: the host's context has no place to be registered");
            return false;
        }

        var program = Files.ReadAllText(programPath);
        var programRoot = CSharpSyntaxTree.ParseText(program).GetCompilationUnitRoot();
        var build = programRoot.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).OfType<LocalDeclarationStatementSyntax>()
            .FirstOrDefault(declaration => declaration.Declaration.Variables.Any(variable =>
                variable.Initializer?.Value is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Build", Expression: IdentifierNameSyntax } }));
        if (build?.Declaration.Variables[0].Initializer?.Value is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax builderName } })
        {
            report.Notes.Add($"{Relative(programPath)} has no `var app = builder.Build();` among its statements: the host's context has no place to be registered");
            return false;
        }

        if (builderName.Identifier.ValueText != "builder" && members.Any(member => member.UsesBuilder))
        {
            report.Notes.Add($"{Relative(programPath)} names its builder {builderName.Identifier.ValueText}, and the contexts' options use `builder`: the host's context is not written");
            return false;
        }

        // The host's context: a name nothing of the solution has.
        var names = parsed.Values.SelectMany(file => file.Root.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken)).Select(token => token.ValueText))
            .Concat(files.SelectMany(file => Regex.Matches(Files.ReadAllText(file), @"\b\w*DbContext\w*\b").Select(match => match.Value))).ToHashSet(StringComparer.Ordinal);
        var simple = "ApplicationDbContext";
        for (var number = 2; names.Contains(simple); number++)
        {
            simple = $"HostDbContext{number.ToString(CultureInfo.InvariantCulture)}";
        }

        var hostName = Regex.Replace(Path.GetFileNameWithoutExtension(hostPath), @"[^\w]", "_");
        if (hostName.Length == 0 || char.IsDigit(hostName[0]))
        {
            hostName = "_" + hostName;
        }

        var provider = members[0].Context.Provider!;
        var assemblies = string.Join(", ", members.Select(member => member.Project.AssemblyName ?? member.Project.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(name => $"\"{name}\""));

        // 1. The host's project: the provider, and FusionModules.EntityFrameworkCore as its modules reference FusionModules.
        var references = HostContextReferences(members, hostPath, provider);
        if (references is null)
        {
            return false;
        }

        // 2. The modules' files.
        var edits = new Dictionary<string, List<(int Start, int Length, string With)>>(StringComparer.OrdinalIgnoreCase);
        var deleted = new List<string>();
        var needsUsing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Edit(string file, int start, int length, string with)
        {
            if (!edits.TryGetValue(file, out var list))
            {
                edits[file] = list = [];
            }

            list.Add((start, length, with));
        }

        var keptClasses = new List<ContextSite>();
        foreach (var site in members)
        {
            var text = parsed[site.RegistrationFile].Text;
            var (start, length) = SpanEdits.Lines(text, site.Registration.Span);
            Edit(site.RegistrationFile, start, length, string.Empty);
            foreach (var (file, from, count) in site.Retypes)
            {
                Edit(file, from, count, "DbContext");
                needsUsing.Add(file);
            }

            if (site.MigrationFiles.Count > 0)
            {
                keptClasses.Add(site);
            }
            else
            {
                var unit = parsed[site.ClassFile].Root;
                var alone = unit.Members.Count == 1 && (unit.Members[0] == site.Class ||
                    (unit.Members[0] is BaseNamespaceDeclarationSyntax { Members: [var only] } && only == site.Class));
                if (alone)
                {
                    deleted.Add(site.ClassFile);
                }
                else
                {
                    var (classStart, classLength) = SpanEdits.Lines(parsed[site.ClassFile].Text, site.Class.Span);
                    Edit(site.ClassFile, classStart, classLength, string.Empty);
                }
            }
        }

        // The files, as they are once the edits are made: a file with an edit and a using of its own.
        foreach (var file in needsUsing.Where(file => !deleted.Contains(file, StringComparer.OrdinalIgnoreCase)))
        {
            if (!Regex.IsMatch(parsed[file].Text, @"^\s*(global\s+)?using\s+Microsoft\.EntityFrameworkCore\s*;", RegexOptions.Multiline | RegexOptions.ExplicitCapture))
            {
                var tree = parsed[file].Root;
                var at = tree.Usings.FirstOrDefault()?.SpanStart ?? tree.Externs.LastOrDefault()?.FullSpan.End ?? tree.Members.FirstOrDefault()?.SpanStart ?? 0;
                var newLine = Markers.NewLineOf(parsed[file].Text);
                Edit(file, at, 0, tree.Usings.Count == 0 ? $"using Microsoft.EntityFrameworkCore;{newLine}{newLine}" : $"using Microsoft.EntityFrameworkCore;{newLine}");
            }
        }

        foreach (var (file, list) in edits)
        {
            if (!deleted.Contains(file, StringComparer.OrdinalIgnoreCase))
            {
                Files.Write(file, SpanEdits.Apply(parsed[file].Text, list));
            }
        }

        var overlay = Files.Overlay!;
        foreach (var file in deleted)
        {
            overlay.Delete(file);
        }

        // 3. The host: its project, its context, its program.
        Files.Write(hostPath, references);
        var contextPath = Path.Combine(hostDirectory, simple + ".cs");
        Files.Write(contextPath, $$"""
            using FusionModules.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore;

            namespace {{hostName}};

            /// <summary>
            /// The context of the modules that share one database ({{string.Join(", ", members.Select(member => member.Simple))}} before join). Its model is
            /// the union of what those modules configure: UseModules, where it is registered in Program.cs, names them.
            /// </summary>
            internal sealed class {{simple}}(DbContextOptions<{{simple}}> options) : DbContext(options)
            {
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    base.OnModelCreating(modelBuilder);

                    // The configurations of the modules UseModules named.
                    modelBuilder.ApplyModuleConfigurations(this);
                }
            }

            """);

        var lineEnd = Markers.NewLineOf(program);
        var registration = new StringBuilder();
        registration.Append(CultureInfo.InvariantCulture, $"// The contexts of {string.Join(", ", members.Select(member => member.Simple))} were one database's: join made them one context, of the modules that had them.{lineEnd}");
        registration.Append(CultureInfo.InvariantCulture, $"{builderName.Identifier.ValueText}.Services.AddDbContext<{simple}>({members[0].Parameter} => {members[0].Body}{lineEnd}    .UseModules({assemblies}));{lineEnd}");
        registration.Append(CultureInfo.InvariantCulture, $"{builderName.Identifier.ValueText}.Services.AddTransient<DbContext>(sp => sp.GetRequiredService<{simple}>());{lineEnd}{lineEnd}");
        var (buildStart, _) = SpanEdits.Lines(program, build.Span);
        var withRegistration = program.Insert(buildStart, registration.ToString());
        var programTree = CSharpSyntaxTree.ParseText(withRegistration).GetCompilationUnitRoot();
        var usings = new StringBuilder();
        foreach (var directive in new[] { "Microsoft.EntityFrameworkCore", "FusionModules.EntityFrameworkCore", hostName })
        {
            if (!Regex.IsMatch(withRegistration, $@"^\s*using\s+{Regex.Escape(directive)}\s*;", RegexOptions.Multiline))
            {
                usings.Append(CultureInfo.InvariantCulture, $"using {directive};{lineEnd}");
            }
        }

        if (usings.Length > 0)
        {
            var at = programTree.Usings.LastOrDefault()?.FullSpan.End ?? programTree.Externs.LastOrDefault()?.FullSpan.End ?? 0;
            withRegistration = withRegistration.Insert(at, programTree.Usings.Count == 0 ? usings.ToString() + lineEnd : usings.ToString());
        }

        Files.Write(programPath, withRegistration);

        merged = new MergedContexts { HostType = $"{hostName}.{simple}", HostSimple = simple, Members = [.. members.Select(member => (member.Host, member.Context))] };

        // The lines: what was merged, what is the owner's to do.
        report.Notes.Add($"{Relative(contextPath)}: one context of the host for {string.Join(", ", members.Select(member => member.Place))} — one database ({members[0].Context.Provider}); registered in {Relative(programPath)} with UseModules({assemblies}), and DbContext resolves to it");
        foreach (var site in members)
        {
            report.Notes.Add($"{site.Place} is the host's {simple} now: its AddDbContext<{site.Simple}> in {Relative(site.RegistrationFile)} is gone, its consumers ask for DbContext{(site.MigrationFiles.Count > 0 ? string.Empty : $", the class {site.Simple} is deleted")}");
        }

        foreach (var site in keptClasses)
        {
            report.Notes.Add($"{Relative(site.ClassFile)}: {site.Simple} stays — {site.MigrationFiles.Count.ToString(CultureInfo.InvariantCulture)} file(s) of its migrations name it ({string.Join(", ", site.MigrationFiles.Select(Relative).Order(StringComparer.Ordinal).Take(3))}{(site.MigrationFiles.Count > 3 ? ", …" : string.Empty)}); nothing registers it now");
        }

        // Migrations: the tool makes none and moves none.
        var migrated = members.Where(site => site.MigrationFiles.Count > 0).ToList();
        report.Notes.Add($"migrations: {(migrated.Count == 0 ? "none of the merged contexts has any in the sources" : string.Join("; ", migrated.Select(site => $"{site.Simple} has {site.MigrationFiles.Count.ToString(CultureInfo.InvariantCulture)} file(s) in {Relative(Path.GetDirectoryName(site.MigrationFiles.Order(StringComparer.Ordinal).First())!)}")))}; the host's {simple} has none, and join does not make or move one — " +
                         $"add the baseline: dotnet ef migrations add Baseline --context {simple} from the host (a design-time factory that calls UseModules({assemblies}) with the provider's options), then mark it applied in each existing database's __EFMigrationsHistory instead of running it (references/data.md, scenario C)");
        foreach (var site in members.Where(site => site.MigrateCalls.Count > 0))
        {
            report.Notes.Add($"{string.Join(", ", site.MigrateCalls)}: Migrate runs where {site.Simple} did — over the host's {simple} now, which applies nothing until the baseline is there");
        }

        return true;
    }

    /// <summary>The host's project file with what the context needs — the provider and FusionModules.EntityFrameworkCore —, or null (a line says why).</summary>
    private string? HostContextReferences(List<ContextSite> members, string hostPath, string provider)
    {
        var text = Files.ReadAllText(hostPath);
        var document = XDocument.Parse(text);
        var directory = Path.GetDirectoryName(hostPath)!;
        bool Has(string include) => document.Descendants().Any(element => element.Name.LocalName is "PackageReference" or "Reference" or "ProjectReference" &&
            Path.GetFileNameWithoutExtension(((string?)element.Attribute("Include") ?? string.Empty).Replace('\\', '/')) == include || (string?)element.Attribute("Include") == include);

        var lines = new List<string>();
        var providerPackage = members[0].Project.PackageReferences.First(package => package.Id == provider);
        if (!Has(provider))
        {
            var element = XDocument.Parse(Files.ReadAllText(Path.Combine(root, members[0].Project.Path))).Descendants()
                .FirstOrDefault(item => item.Name.LocalName == "PackageReference" && (string?)item.Attribute("Include") == provider);
            lines.Add("    " + (element is null ? ProviderReference(provider, providerPackage.Requested, directory, root) : element.ToString(SaveOptions.DisableFormatting)));
        }

        if (!Has("FusionModules.EntityFrameworkCore"))
        {
            var reference = EntityFrameworkReference(members, directory);
            if (reference is null)
            {
                report.Notes.Add($"the host cannot reference FusionModules.EntityFrameworkCore as {members[0].Host.Service}'s project references FusionModules (a package, a project beside it or an assembly beside it): the contexts are not merged");
                return null;
            }

            lines.Add("    " + reference);
        }

        if (lines.Count == 0)
        {
            return text;
        }

        var newLine = Markers.NewLineOf(text);
        var end = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        return string.Concat(text.AsSpan(0, end), $"  <ItemGroup>{newLine}{string.Join(newLine, lines)}{newLine}  </ItemGroup>{newLine}{newLine}", text.AsSpan(end));
    }

    /// <summary>FusionModules.EntityFrameworkCore, referenced as the module projects reference FusionModules: the same package, the project or the assembly beside it.</summary>
    private string? EntityFrameworkReference(List<ContextSite> members, string hostDirectory)
    {
        foreach (var member in members)
        {
            var path = Path.Combine(root, member.Project.Path);
            var document = XDocument.Parse(Files.ReadAllText(path));
            foreach (var item in document.Descendants().Where(element => element.Name.LocalName is "PackageReference" or "ProjectReference" or "Reference"))
            {
                var include = ((string?)item.Attribute("Include") ?? string.Empty).Replace('\\', '/');
                if (item.Name.LocalName == "PackageReference" && include == "FusionModules.EntityFrameworkCore")
                {
                    return item.ToString(SaveOptions.DisableFormatting);
                }
            }

            foreach (var item in document.Descendants().Where(element => element.Name.LocalName is "PackageReference" or "ProjectReference" or "Reference"))
            {
                var include = ((string?)item.Attribute("Include") ?? string.Empty).Replace('\\', '/');
                var copy = new XElement(item);
                switch (item.Name.LocalName)
                {
                    case "PackageReference" when include == "FusionModules":
                        copy.SetAttributeValue("Include", "FusionModules.EntityFrameworkCore");
                        return copy.ToString(SaveOptions.DisableFormatting);
                    case "ProjectReference" when Path.GetFileNameWithoutExtension(include) == "FusionModules":
                        var sibling = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, include, "..", "..", "FusionModules.EntityFrameworkCore", "FusionModules.EntityFrameworkCore.csproj"));
                        if (File.Exists(sibling))
                        {
                            copy.SetAttributeValue("Include", Path.GetRelativePath(hostDirectory, sibling).Replace('\\', '/'));
                            return copy.ToString(SaveOptions.DisableFormatting);
                        }

                        break;
                    case "Reference" when include == "FusionModules":
                        var hint = (string?)item.Attribute("HintPath") ?? item.Elements().FirstOrDefault(element => element.Name.LocalName == "HintPath")?.Value;
                        if (hint is not null)
                        {
                            var assembly = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, hint.Replace('\\', '/'), "..", "FusionModules.EntityFrameworkCore.dll"));
                            if (File.Exists(assembly))
                            {
                                return $"""<Reference Include="FusionModules.EntityFrameworkCore" HintPath="{Path.GetRelativePath(hostDirectory, assembly).Replace('\\', '/')}" />""";
                            }
                        }

                        break;
                    default:
                        break;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The services' contexts and their registrations are gone, and the host's context stands for them: what the services composed
    /// is changed so, in the inventory the host is compared with — the declared edit of the merge.
    /// </summary>
    internal void DeclareMerge(InventoryDocument expected)
    {
        if (merged is not { } m)
        {
            return;
        }

        foreach (var service in m.Members.Select(member => member.Host.Service).Distinct(StringComparer.Ordinal))
        {
            if (expected.Hosts.FirstOrDefault(item => item.Service == service)?.Runtime is not { } runtime)
            {
                continue;
            }

            var gone = m.Members.Where(member => member.Host.Service == service).Select(member => member.Context.Type).ToList();
            var simples = gone.Select(type => type[(type.LastIndexOfAny(['.', '+']) + 1)..]).ToList();
            var contexts = runtime.DbContexts ?? [];
            runtime.DbContexts = [.. contexts.Where(context => !gone.Contains(context.Type)),
                .. contexts.Where(context => gone.Contains(context.Type)).Select(context => Clone(context, m.HostType))];
            runtime.Services = [.. (runtime.Services ?? []).Where(service => !simples.Any(simple => Mentions(service, simple)))];
        }
    }

    private static ProbeDbContext Clone(ProbeDbContext context, string type) => new()
    {
        Type = type,
        Assembly = context.Assembly,
        Lifetime = context.Lifetime,
        Pooled = context.Pooled,
        Provider = context.Provider,
        ConnectionString = context.ConnectionString,
        MigrationsAssembly = context.MigrationsAssembly,
        MigrationsHistoryTable = context.MigrationsHistoryTable,
        Error = context.Error,
        Model = context.Model,
        ModelError = context.ModelError,
    };

    private static bool Mentions(ProbeService service, string simple)
    {
        var word = new Regex($@"(?<![\w]){Regex.Escape(simple)}(?![\w])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return word.IsMatch(service.ServiceType) || (service.ImplementationType is { } implementation && word.IsMatch(implementation));
    }

    /// <summary>The host's registrations of its own context, set aside from the comparison: they are the merge's, and a later run's baseline has them.</summary>
    internal void DeclareInHost(HostInfo host)
    {
        if (merged is not { } m || host.Runtime is not { } runtime)
        {
            return;
        }

        var ours = (runtime.Services ?? []).Where(service => service.ServiceType == EfDbContext || Mentions(service, m.HostSimple)).ToList();
        m.HostServices.Clear();
        m.HostServices.AddRange(ours);
        runtime.Services = [.. (runtime.Services ?? []).Except(ours)];
    }

    /// <summary>The baseline of the services as they composed, with the merge: a later run compares the host with that.</summary>
    internal void MergeIntoBaseline(string baselinePath)
    {
        if (merged is not { } m || !Files.Exists(baselinePath))
        {
            return;
        }

        var kept = JsonSerializer.Deserialize<InventoryDocument>(Files.ReadAllText(baselinePath), JsonFormat.Options)!;
        DeclareMerge(kept);
        if (kept.Hosts.FirstOrDefault(host => m.Members.Any(member => member.Host.Service == host.Service))?.Runtime is { } runtime)
        {
            runtime.Services = [.. (runtime.Services ?? []), .. m.HostServices];
        }

        Files.Write(baselinePath, JsonSerializer.Serialize(kept, JsonFormat.Options) + "\n");
    }
}
