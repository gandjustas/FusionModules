using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FusionModules.Tool.Tests;

/// <summary>
/// Source compiled in memory into what the analysis reads, without MSBuild: the tests of the graph,
/// the walk, the metrics and the proposal say what code they are about, and run in milliseconds.
/// The framework is a handful of stubs under the framework's own names, which is all the analysis
/// goes by; they are a referenced assembly, not source, so they are not part of what is measured.
/// </summary>
internal static class Code
{
    private const string Framework = """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;

        namespace Microsoft.AspNetCore.Http
        {
            public class HttpContext { }
            public delegate Task RequestDelegate(HttpContext context);
        }
        namespace Microsoft.AspNetCore.Routing
        {
            public interface IEndpointRouteBuilder { }
        }
        namespace Microsoft.AspNetCore.Mvc.Rendering
        {
            public class TagBuilder { }
        }
        namespace Microsoft.AspNetCore.Http.Extensions
        {
            public class QueryBuilder { }
        }
        namespace Microsoft.AspNetCore.Builder
        {
            public sealed class WebApplicationBuilder { }
            public class WebApplication : Microsoft.AspNetCore.Routing.IEndpointRouteBuilder
            {
                public static WebApplication Create() => new();
                public void Run() { }
            }
            public static class EndpointRouteBuilderExtensions
            {
                public static object MapGet(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string pattern, Delegate handler) => endpoints;
                public static object MapPost(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string pattern, Delegate handler) => endpoints;
            }
        }
        namespace Microsoft.AspNetCore.Mvc
        {
            public abstract class ControllerBase { }
            public abstract class Controller : ControllerBase, Microsoft.AspNetCore.Mvc.Filters.IActionFilter
            {
                public virtual void OnActionExecuting(object context) { }
            }
            public sealed class NonActionAttribute : Attribute { }
            public sealed class FromServicesAttribute : Attribute { }
            public abstract class ViewComponent { }
        }
        namespace Microsoft.AspNetCore.Mvc.Filters
        {
            public interface IActionFilter { void OnActionExecuting(object context); }
            public interface IPageFilter { void OnPageHandlerExecuting(object context); }
        }
        namespace Microsoft.AspNetCore.Mvc.RazorPages
        {
            public abstract class PageModel : Microsoft.AspNetCore.Mvc.Filters.IPageFilter
            {
                public virtual void OnPageHandlerExecuting(object context) { }
            }
        }
        namespace Microsoft.AspNetCore.SignalR
        {
            public abstract class Hub { }
            public abstract class Hub<T> : Hub where T : class { }
        }
        namespace Microsoft.AspNetCore.Hosting
        {
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
            public sealed class HostingStartupAttribute : Attribute { public HostingStartupAttribute(Type type) { } }
        }
        namespace FusionModules
        {
            public abstract class ModuleBase
            {
                protected virtual void ConfigureServices(Microsoft.Extensions.Hosting.IHostApplicationBuilder builder) { }
                protected virtual void Configure(Microsoft.AspNetCore.Builder.WebApplication app) { }
            }
        }
        namespace Microsoft.Extensions.Hosting
        {
            public interface IHostApplicationBuilder { Microsoft.Extensions.DependencyInjection.IServiceCollection Services { get; } }
            public interface IHostedService { Task StartAsync(CancellationToken cancellationToken); Task StopAsync(CancellationToken cancellationToken); }
            public abstract class BackgroundService : IHostedService
            {
                protected abstract Task ExecuteAsync(CancellationToken stoppingToken);
                public Task StartAsync(CancellationToken cancellationToken) => ExecuteAsync(cancellationToken);
                public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            }
        }
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContext
            {
                protected virtual void OnModelCreating(ModelBuilder modelBuilder) { }
                public DbSet<T> Set<T>() where T : class => new();
                public int SaveChanges() => 0;
            }
            public class DbSet<T> where T : class
            {
                public void Add(T entity) { }
                public T? Find(int id) => null;
                public List<T> ToList() => new();
            }
            public class ModelBuilder
            {
                public EntityTypeBuilder<T> Entity<T>() where T : class => new();
                public ModelBuilder ApplyConfiguration<T>(IEntityTypeConfiguration<T> configuration) where T : class => this;
                public ModelBuilder ApplyConfigurationsFromAssembly(System.Reflection.Assembly assembly) => this;
            }
            public class EntityTypeBuilder<T> where T : class
            {
                public EntityTypeBuilder<T> ToTable(string name) => this;
                public EntityTypeBuilder<T> HasKey(string name) => this;
            }
            public interface IEntityTypeConfiguration<T> where T : class { void Configure(EntityTypeBuilder<T> builder); }
        }
        namespace Microsoft.Extensions.Logging
        {
            public enum LogLevel { Debug, Information }
            public interface ILogger { bool IsEnabled(LogLevel logLevel); }
        }
        namespace FluentValidation
        {
            public abstract class AbstractValidator<T> { }
        }
        namespace MediatR
        {
            public interface INotificationHandler<T> { Task Handle(T notification, CancellationToken cancellationToken); }
            public interface IRequestHandler<TRequest, TResponse> { Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken); }
            public class MediatRServiceConfiguration { public MediatRServiceConfiguration RegisterServicesFromAssembly(System.Reflection.Assembly assembly) => this; }
        }
        namespace Microsoft.Extensions.DependencyInjection
        {
            public interface IServiceCollection { }
            public static class ServiceCollectionServiceExtensions
            {
                public static IServiceCollection AddSingleton<TService, TImplementation>(this IServiceCollection services) where TImplementation : TService => services;
                public static IServiceCollection AddSingleton<TService>(this IServiceCollection services) => services;
                public static IServiceCollection AddSingleton<TService>(this IServiceCollection services, Func<IServiceProvider, TService> implementationFactory) => services;
                public static IServiceCollection AddScoped(this IServiceCollection services, Type serviceType, Type implementationType) => services;
                public static IServiceCollection AddHostedService<THostedService>(this IServiceCollection services) => services;
                public static IServiceCollection Scan(this IServiceCollection services, Action<object> action) => services;
                public static T GetRequiredService<T>(this IServiceProvider provider) => default!;
            }
            public class ServiceDescriptor
            {
                public ServiceDescriptor(Type serviceType, Type implementationType, int lifetime) { }
            }
            public static class ServiceCollectionDescriptorExtensions
            {
                public static IServiceCollection Add(this IServiceCollection services, ServiceDescriptor descriptor) => services;
            }
            public interface IMvcBuilder { IServiceCollection Services { get; } }
            public static class AssemblyScanExtensions
            {
                public static IServiceCollection AddMediatR(this IServiceCollection services, Action<MediatR.MediatRServiceConfiguration> configure) => services;
                public static IServiceCollection AddValidatorsFromAssembly(this IServiceCollection services, System.Reflection.Assembly assembly, bool includeInternalTypes = false) => services;
                public static IServiceCollection AddValidatorsFromAssemblyContaining<T>(this IServiceCollection services) => services;
                public static IServiceCollection AddAutoMapper(this IServiceCollection services, params Type[] types) => services;
                public static IMvcBuilder AddApplicationPart(this IMvcBuilder builder, System.Reflection.Assembly assembly) => builder;
            }
        }
        """;

    private const string Usings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    private static readonly Lazy<List<MetadataReference>> References = new(() =>
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is var name && (name.StartsWith("System.", StringComparison.Ordinal) || name is "netstandard.dll" or "mscorlib.dll"))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
        var framework = CSharpCompilation.Create(
            "Framework", [CSharpSyntaxTree.ParseText(Framework)], references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = framework.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("The framework stubs do not compile:\n" + string.Join("\n", errors));
        }

        references.Add(framework.ToMetadataReference());
        return references;
    });

    /// <summary>A project of files: a path as the project shows it, and its source.</summary>
    internal sealed record Project(string Name, bool Executable, string[] References, params (string File, string Source)[] Files)
    {
        /// <summary>Whether nullable reference types are on: the project's own setting, which the SDK's projects differ in.</summary>
        public bool Nullable { get; init; } = true;

        /// <summary>The language version the project compiles: the newest, unless it says.</summary>
        public LanguageVersion Language { get; init; } = LanguageVersion.Default;

        /// <summary>Whether the library is shipped as a package: the evaluated IsPackable, which is true of a library unless it says not.</summary>
        public bool Packable { get; init; } = true;

        /// <summary>A client program (MAUI, WPF, WebAssembly): the inventory's kind "client".</summary>
        public bool Client { get; init; }

        /// <summary>A console program: the inventory's kind "console", whose Main is its entry.</summary>
        public bool Console { get; init; }

        /// <summary>The inventory's target frameworks of the project: none unless the test says.</summary>
        public string[] Frameworks { get; init; } = [];

        /// <summary>The inventory's package references of the project, as id/version: none unless the test says.</summary>
        public string[] Packages { get; init; } = [];
    }

    public static Project Library(string name, string[] references, params (string File, string Source)[] files) => new(name, false, references, files);

    public static Project Program(string name, string[] references, params (string File, string Source)[] files) => new(name, true, references, files);

    /// <summary>The projects compiled, referenced ones first; a source that does not compile fails the test by name.</summary>
    public static List<SourceProject> Compile(params Project[] projects)
    {
        var compiled = new Dictionary<string, SourceProject>(StringComparer.Ordinal);
        // As the SDK passes them on: a project compiles against what its references reference too.
        IEnumerable<string> Closure(Project project) =>
            project.References.Concat(project.References.SelectMany(r => Closure(projects.Single(p => p.Name == r)))).Distinct(StringComparer.Ordinal);
        foreach (var project in projects)
        {
            var directory = Path.Combine(Path.GetTempPath(), "code", project.Name);
            var parse = new CSharpParseOptions(project.Language);
            var files = new Dictionary<SyntaxTree, SourceFile>
            {
                [CSharpSyntaxTree.ParseText(Usings, parse, path: Path.Combine(directory, "obj", "Usings.g.cs"))] = new SourceFile("obj/Usings.g.cs", Generated: true),
            };
            foreach (var (file, source) in project.Files)
            {
                // "../Shared/X.cs" is a file compiled from outside the project, shown under its name.
                var linked = file.StartsWith("../", StringComparison.Ordinal);
                var path = Path.GetFullPath(Path.Combine(directory, file));
                // A file under obj/ is what the build or a generator wrote.
                files[CSharpSyntaxTree.ParseText(source, parse, path: path)] = new SourceFile(linked ? Path.GetFileName(file) : file, Generated: file.StartsWith("obj/", StringComparison.Ordinal));
            }

            var compilation = CSharpCompilation.Create(
                project.Name,
                files.Keys,
                [.. References.Value, .. Closure(project).Select(r => compiled[r].Compilation.ToMetadataReference())],
                new CSharpCompilationOptions(project.Executable ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: project.Nullable ? NullableContextOptions.Enable : NullableContextOptions.Disable));
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (errors.Count > 0)
            {
                throw new InvalidOperationException($"{project.Name} does not compile:\n" + string.Join("\n", errors));
            }

            compiled[project.Name] = new SourceProject
            {
                Name = project.Name,
                Path = Path.Combine(directory, project.Name + ".csproj"),
                Directory = directory,
                AssemblyName = project.Name,
                Compilation = compilation,
                Files = files,
                References = [.. project.References],
            };
        }

        return [.. compiled.Values];
    }

    /// <summary>An inventory that names the executables as hosts, with whatever the test says the probe saw.</summary>
    public static InventoryDocument Inventory(IEnumerable<Project> projects, params (string Host, ProbeOutput Runtime)[] runtimes)
    {
        var document = new InventoryDocument { Tool = "test", Root = Path.Combine(Path.GetTempPath(), "code"), Input = new InputInfo { Path = "Code.slnx", Kind = "solution" } };
        foreach (var project in projects)
        {
            var path = $"{project.Name}/{project.Name}.csproj";
            document.Projects.Add(new ProjectInfo
            {
                Path = path, Name = project.Name, Kind = project.Client ? "client" : project.Console ? "console" : project.Executable ? "web" : IsTest(project) ? "test" : "library", InSolution = true, IsPackable = project is { Executable: false, Packable: true },
                TargetFrameworks = [.. project.Frameworks],
                PackageReferences = [.. project.Packages.Select(p => p.Split('/')).Select(p => new PackageInfo { Id = p[0], Requested = p.ElementAtOrDefault(1), Resolved = p.ElementAtOrDefault(1) })],
            });
            if (project is { Executable: true, Client: false })
            {
                document.Hosts.Add(new HostInfo { Service = project.Name, Project = path, Runtime = runtimes.FirstOrDefault(r => r.Host == project.Name).Runtime });
            }
        }

        return document;
    }

    /// <summary>A project named ...Tests is a test project: read for what it names, and not measured.</summary>
    internal static bool IsTest(Project project) => project.Name.EndsWith("Tests", StringComparison.Ordinal);

    /// <summary>One program, "App", with an empty Program.cs and these files, analysed.</summary>
    public static Analysis Of(params (string File, string Source)[] files) =>
        Analyze([Program("App", [], [("Program.cs", "return;"), .. files])]);

    public static Analysis Analyze(Project[] projects, string objective = "pareto", params (string Host, ProbeOutput Runtime)[] runtimes)
    {
        var inventory = Inventory(projects, runtimes);
        var options = new EvaluateOptions { NoInventory = runtimes.Length == 0 };
        var compiled = Compile(projects);
        var tests = projects.Where(IsTest).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        return Analyzer.Measure(
            inventory, Analyzer.HostStates(inventory, options), [.. compiled.Where(c => !tests.Contains(c.Name))], objective, [], "abc1234", _ => { },
            testSources: [.. compiled.Where(c => tests.Contains(c.Name))]);
    }

    /// <summary>The evaluate document of the projects, as <c>evaluate --no-inventory</c> makes it.</summary>
    public static EvaluateDocument Evaluation(Project[] projects, string? label = null, double below = 0.1) =>
        Evaluate.Report(Analyze(projects), new EvaluateOptions { NoInventory = true, Label = label, UnderusedBelow = below });

    /// <summary>What the Markdown writer says of a document, with the line ends of any system.</summary>
    public static string Markdown(EvaluateDocument document, string detail = "folders")
    {
        using var writer = new StringWriter();
        EvaluateWriter.Write(writer, document, detail);
        return writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Counts as a report writes them: 1/2/3.</summary>
    public static string Distances(List<int> counts) => string.Join("/", counts);

    /// <summary>The profile of a cut, with the links it computes for itself.</summary>
    public static CutProfile ProfileOf(Forest forest, CohesionMetrics[] cohesion, IReadOnlyList<int> modules) =>
        Cuts.Profile(forest, cohesion, modules, Cuts.ModuleLinks(forest, modules));

    /// <summary>A node of the graph by its name.</summary>
    public static int Node(this CodeGraph graph, string name) =>
        Enumerable.Range(0, graph.Count).Single(n => graph[n].Name == name);

    /// <summary>A node of the forest by its path.</summary>
    public static ForestNode At(this Forest forest, string path) => forest.Nodes.Single(n => n.Path == path);

    public static CohesionMetrics CohesionOf(this Analysis analysis, string path) => analysis.Cohesion[analysis.Forest.At(path).Index];
}
