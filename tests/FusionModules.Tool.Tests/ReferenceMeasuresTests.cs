using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Tests;

/// <summary>The radius of a change and the use of each project reference: fixtures with a known answer.</summary>
public class ReferenceMeasuresTests
{
    private const string CoreSource = """
        namespace Core;
        public class Thing { public static int Value() => 1; }
        public class Other { public static int Value() => 2; }
        """;

    private static Code.Project Core() => Code.Library("Core", [], ("Core.cs", CoreSource));

    /// <summary>App → Mid → Core: Mid calls Core, App calls Mid.</summary>
    private static Code.Project[] Chain() =>
    [
        Core(),
        Code.Library("Mid", ["Core"], ("Wrapper.cs", "namespace Mid; public static class Wrapper { public static int Run() => Core.Thing.Value(); }")),
        Code.Program("App", ["Mid"], ("Program.cs", "Mid.Wrapper.Run();")),
    ];

    private static Code.Project[] Diamond() =>
    [
        Core(),
        Code.Library("Left", ["Core"], ("L.cs", "namespace Left; public static class L { public static int Run() => Core.Thing.Value(); }")),
        Code.Library("Right", ["Core"], ("R.cs", "namespace Right; public static class R { public static int Run() => Core.Other.Value(); }")),
        Code.Program("App", ["Left", "Right"], ("Program.cs", "Left.L.Run(); Right.R.Run();")),
    ];

    private static RadiusReport Radius(params Code.Project[] projects) => ReferenceMeasures.Radius(Code.Analyze(projects));

    private static UnderusedReport Usage(double threshold, params Code.Project[] projects) => ReferenceMeasures.Underused(Code.Analyze(projects), threshold);

    // ---- The radius of a change ----

    /// <summary>
    /// A modular monolith that finds its modules among the loaded assemblies names no type of theirs: the report said to remove the
    /// bootstrapper's references, which are what puts the modules beside it (Confab: 7 of them, Inflow: 5).
    /// </summary>
    [Test]
    [Arguments("foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) { }", "public class Rules { }", "loaded")]
    [Arguments("", "public class Orders : Microsoft.AspNetCore.Mvc.ControllerBase { public string Index() => \"\"; }", "loaded")]
    [Arguments("", "public class Rules { }", "unused")]
    public async Task AReferenceThatNamesNoType_AndPutsAModuleBesideAProgramThatFindsIt_IsNotUnused(string program, string module, string status)
    {
        var report = Usage(0.1,
            Code.Library("Sales.Core", [], ("Core.cs", "namespace Sales.Core; public class Core { }")),
            Code.Library("Sales", ["Sales.Core"], ("Sales.cs", $"namespace Sales; {module} public class Uses {{ public object Core() => new Sales.Core.Core(); }}")),
            Code.Program("Host", ["Sales", "Sales.Core"], ("Program.cs", $"{program} return;")));

        await Assert.That(report.References.Single(r => r.From == "Host" && r.To == "Sales").Status).IsEqualTo(status);
        // Beside the program without this reference too: through Sales.
        await Assert.That(report.References.Single(r => r.From == "Host" && r.To == "Sales.Core").Status).IsEqualTo("unused");
    }

    /// <summary>
    /// The migrations are left out of the graph, and a project of them names its contexts nowhere else: the report's first step was to remove
    /// the reference it does not compile without (fullstackhero's starter kit: 11 references).
    /// </summary>
    [Test]
    public async Task AMigrationsProject_UsesTheContextsItsMigrationsName()
    {
        var usage = Usage(0.1,
            Code.Library("Orders", [], ("Orders.cs", "namespace Orders; public class OrdersContext : Microsoft.EntityFrameworkCore.DbContext { }")),
            Code.Library("Common", [], ("Common.cs", "namespace Common; public class Clock { }")),
            Code.Library("Migrations", ["Orders", "Common"], ("Initial.cs", """
                using Common;
                namespace Migrations
                {
                    [Of(typeof(Orders.OrdersContext))]
                    public class Initial : Microsoft.EntityFrameworkCore.Migrations.Migration { }
                    public class OfAttribute(System.Type context) : System.Attribute { public System.Type Context => context; }
                }
                namespace Microsoft.EntityFrameworkCore.Migrations { public abstract class Migration { } }
                """)),
            Code.Program("App", ["Migrations"], ("Program.cs", "return;")));

        var orders = usage.References.Single(r => r is { From: "Migrations", To: "Orders" });
        await Assert.That((orders.Used, orders.Status)).IsEqualTo((1, "used"));
        await Assert.That(orders.UsedTypes!).IsEquivalentTo(["OrdersContext"]);
        // Only a using names the other's namespace: that is no use of a type.
        await Assert.That(usage.References.Single(r => r is { From: "Migrations", To: "Common" }).Status).IsEqualTo("unused");
    }

    /// <summary>The model a migration carries is the whole one again, in calls of EF: it is not read. Any other method of that name is.</summary>
    [Test]
    [Arguments("protected override void BuildTargetModel(ModelBuilder modelBuilder)", false)]
    [Arguments("protected override void BuildModel(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)", false)]
    [Arguments("protected override void Up(MigrationBuilder migrationBuilder)", true)]
    [Arguments("protected override void OnModelCreating(ModelBuilder modelBuilder)", true)]
    [Arguments("public void BuildModel(ModelBuilder modelBuilder)", true)]
    [Arguments("protected override void BuildModel(ModelBuilder modelBuilder, int version)", true)]
    [Arguments("protected override void BuildModel(CarModel model)", true)]
    public async Task TheModelOfAMigration_IsNotRead(string method, bool read)
    {
        var root = await Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText($"class C : B {{ {method} {{ Named(); }} }}").GetRootAsync();

        await Assert.That(root.DescendantNodes(CodeFacts.IsRead).OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>().Any(n => n.Identifier.ValueText == "Named")).IsEqualTo(read);
    }

    /// <summary>What it says of the solution's types is known all the same: the type of a property kept as JSON, in a generic, an array or nullable, and one in a typeof.</summary>
    [Test]
    public async Task TheTypesTheModelOfAMigrationNames_AreKnown()
    {
        var types = Code.Library("Types", [], ("Types.cs", "namespace Types; public class Address { } public class Line { } public enum Level { Low } public class Outer { public class Inner { } } public class Unnamed { public static int Call() => 1; }"));
        var migrations = Code.Library("Migrations", ["Types"], ("Initial.cs", """
            using System.Collections.Generic;
            using Types;
            namespace Migrations
            {
                public class Initial : Microsoft.EntityFrameworkCore.Migrations.Migration
                {
                    protected override void BuildTargetModel(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
                    {
                        modelBuilder.Entity("Types.Order", b =>
                        {
                            b.Property<int>("Id");
                            b.Property<Address>("Address");
                            b.Property<List<Line[]>>("Lines");
                            b.Property<Level?>("Level");
                            b.Of(typeof(Types.Outer.Inner), Unnamed.Call());
                        });
                    }
                }
            }
            namespace Microsoft.EntityFrameworkCore
            {
                public class ModelBuilder { public void Entity(string name, System.Action<ModelBuilder> build) { } public void Property<T>(string name) { } public void Of(System.Type type, int n) { } }
            }
            namespace Microsoft.EntityFrameworkCore.Migrations
            {
                public abstract class Migration { protected virtual void BuildTargetModel(ModelBuilder modelBuilder) { } }
            }
            """));
        var analysis = Code.Analyze([types, migrations, Code.Program("App", ["Migrations"], ("Program.cs", "return;"))]);

        var named = Modularize.Declarations.Of(analysis).Named("Migrations", "Migrations.Initial", registrations: false);
        await Assert.That(named.Where(id => id.Contains("Types.", StringComparison.Ordinal)).Select(id => id[(id.LastIndexOf('.') + 1)..])).IsEquivalentTo(["Address", "Line", "Level", "Outer"]);
        await Assert.That(ReferenceMeasures.NamedInSource(analysis.Sources.Single(s => s.Name == "Migrations").Compilation)["Types"]).IsEquivalentTo(["Address", "Line", "Level", "Outer"]);
    }

    /// <summary>What a reference brings in is used where it names nothing itself: a base type two projects away, and a package.</summary>
    [Test]
    public async Task TwoReferencesThatBringTheSameProject_AreNotBothUnused()
    {
        var usage = Usage(0.1,
            Core(),
            Code.Library("Left", ["Core"], ("L.cs", "namespace Left; public class L { public Core.Thing? Thing; }")),
            Code.Library("Right", ["Core"], ("R.cs", "namespace Right; public class R { public Core.Other? Other; }")),
            Code.Program("App", ["Left", "Right"], ("Program.cs", "Core.Thing.Value();")));

        // Either can go, not both: Core comes with them alone.
        await Assert.That(usage.References.Where(r => r.From == "App").Select(r => r.Status).Order(StringComparer.Ordinal)).IsEquivalentTo(["transitive", "unused"]);
    }

    [Test]
    public async Task AReferenceThatAProjectAboveNeeds_IsNotUnused()
    {
        var usage = Usage(0.1,
            Core(),
            Code.Library("Shared", ["Core"], ("S.cs", "namespace Shared; public class S { }")),
            Code.Program("App", ["Shared"], ("Program.cs", "_ = new Shared.S(); Core.Thing.Value();")));

        // Shared names nothing of Core, and App has Core through Shared alone.
        await Assert.That(usage.References.Single(r => r is { From: "Shared", To: "Core" }).Status).IsEqualTo("transitive");
    }

    [Test]
    public async Task APackageThatOnlyAProjectReferenceBrings_LeavesTheCompilePathWithIt()
    {
        var core = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Shop", "Core", "Core.csproj"));
        var mail = Path.Combine(Path.GetTempPath(), "Shop", "Mail", "Mail.csproj");
        var json = $$"""
            {
              "targets": { "net10.0": {
                "Shop.Core/1.0.0": { "type": "project", "dependencies": { "Logging": "1.0.0", "Options": "1.0.0" }, "compile": { "bin/placeholder/Shop.Core.dll": {} } },
                "Logging/1.0.0": { "type": "package", "compile": { "lib/net10.0/Logging.Abstractions.dll": {} } },
                "Options/1.0.0": { "type": "package", "compile": { "lib/net10.0/Options.dll": {} } }
              } },
              "libraries": { "Shop.Core/1.0.0": { "type": "project", "msbuildProject": "../Core/Core.csproj" } },
              "project": {
                "restore": { "projectPath": {{System.Text.Json.JsonSerializer.Serialize(Path.GetFullPath(mail))}}, "frameworks": { "net10.0": { "projectReferences": { {{System.Text.Json.JsonSerializer.Serialize(core)}}: {} } } } },
                "frameworks": { "net10.0": { "dependencies": { "Options": {} } } }
              }
            }
            """;

        await Assert.That(CompilePath.Parse(json, Path.GetTempPath()).Without([(mail, core)])).IsEquivalentTo(["Shop.Core", "Logging.Abstractions"]);
        await Assert.That(CompilePath.Parse(json, Path.GetTempPath()).Without([])).IsEmpty();
    }

    [Test]
    [Arguments("Shop.Tests", true)]
    [Arguments("OrderingTests", true)]
    [Arguments("Shop.Orders.IntegrationTests", true)]
    [Arguments("Shop.UnitTest", true)]
    [Arguments("Shop.Testing", false)]
    [Arguments("Contests", false)]
    [Arguments("SpeedTest", false)]
    public async Task AProjectNamedAsTests_IsATestProject(string name, bool tests) =>
        await Assert.That(TestCode.IsTestsProjectName(name)).IsEqualTo(tests);

    [Test]
    public async Task ChainOfProjects_EachProjectIsReachedByThoseAbove_AtTheirDistance()
    {
        var radius = Radius(Chain());

        await Assert.That(radius.Projects.Select(p => p.Project)).IsEquivalentTo(["Core", "Mid", "App"]);
        var core = radius.Projects.Single(p => p.Project == "Core");
        await Assert.That(Code.Distances(core.Dependents)).IsEqualTo("1/1");
        await Assert.That(core.DependentsTotal).IsEqualTo(2);
        await Assert.That(core.Farthest).IsEqualTo(2);
        await Assert.That(Code.Distances(radius.Projects.Single(p => p.Project == "Mid").Dependents)).IsEqualTo("1");
        await Assert.That(radius.Projects.Single(p => p.Project == "App").DependentsTotal).IsEqualTo(0);

        // The widest radius first.
        await Assert.That(radius.Projects[0].Project).IsEqualTo("Core");

        var totals = radius.Totals;
        await Assert.That(totals.Projects).IsEqualTo(3);
        await Assert.That(totals.References).IsEqualTo(2);
        await Assert.That(totals.Depth).IsEqualTo(2);
        await Assert.That(totals.MeanRadius).IsEqualTo(1.0);
        await Assert.That(totals.MeanRadiusShare).IsEqualTo(0.5);
        await Assert.That(totals.LargestRadius).IsEqualTo(2);
        await Assert.That(totals.LargestRadiusProject).IsEqualTo("Core");
        await Assert.That(totals.MedianDistance).IsEqualTo(1.0);
        await Assert.That(totals.LargestDistance).IsEqualTo(2);
        await Assert.That(totals.TestProjects).IsEqualTo(0);
    }

    [Test]
    public async Task Diamond_TheShortestWayCounts_AndAProjectIsCountedOnce()
    {
        var radius = Radius(Diamond());

        var core = radius.Projects.Single(p => p.Project == "Core");
        await Assert.That(Code.Distances(core.Dependents)).IsEqualTo("2/1");
        await Assert.That(core.DependentsTotal).IsEqualTo(3);
        await Assert.That(radius.Totals.Depth).IsEqualTo(2);
        await Assert.That(radius.Totals.MeanRadius).IsEqualTo((3 + 1 + 1 + 0) / 4.0);
    }

    [Test]
    public async Task ADirectReferenceAndALongerWay_TheDistanceIsTheShorter()
    {
        // App references Core as well as Mid: Core's dependents are Mid and App at 1, and nobody at 2.
        var radius = Radius(
            Core(),
            Code.Library("Mid", ["Core"], ("Wrapper.cs", "namespace Mid; public static class Wrapper { public static int Run() => Core.Thing.Value(); }")),
            Code.Program("App", ["Core", "Mid"], ("Program.cs", "Mid.Wrapper.Run(); Core.Other.Value();")));

        await Assert.That(Code.Distances(radius.Projects.Single(p => p.Project == "Core").Dependents)).IsEqualTo("2");
        await Assert.That(radius.Totals.Depth).IsEqualTo(2);
    }

    [Test]
    public async Task TestProjects_AreReadForTheirReferences_AndAreLeftOutOfTheMeans()
    {
        var radius = Radius([
            .. Chain(),
            Code.Library("Core.Tests", ["Core"], ("T.cs", "namespace T1; public class A { public int V() => Core.Thing.Value(); }")),
            Code.Library("App.Tests", ["App"], ("T.cs", "namespace T2; public class A { }")),
        ]);

        // Still three projects with code, and the radius of the chain.
        await Assert.That(radius.Totals.Projects).IsEqualTo(3);
        await Assert.That(radius.Totals.MeanRadius).IsEqualTo(1.0);
        await Assert.That(radius.Totals.TestProjects).IsEqualTo(2);
        await Assert.That(radius.Totals.WithoutTests).IsEqualTo(0);

        var core = radius.Projects.Single(p => p.Project == "Core");
        await Assert.That(Code.Distances(core.Tests)).IsEqualTo("1/0/1");
        await Assert.That(core.TestsTotal).IsEqualTo(2);
        await Assert.That(core.NearestTest).IsEqualTo(1);
        var mid = radius.Projects.Single(p => p.Project == "Mid");
        await Assert.That(Code.Distances(mid.Tests)).IsEqualTo("0/1");
        await Assert.That(mid.NearestTest).IsEqualTo(2);
        await Assert.That(radius.Projects.Single(p => p.Project == "App").NearestTest).IsEqualTo(1);
        await Assert.That(radius.Totals.MedianNearestTest).IsEqualTo(1.0);
    }

    [Test]
    public async Task WithoutTestProjects_NoProjectIsReachedByATest()
    {
        var radius = Radius(Chain());

        await Assert.That(radius.Totals.WithoutTests).IsEqualTo(3);
        await Assert.That(radius.Totals.MedianNearestTest).IsNull();
        await Assert.That(radius.Projects.All(p => p.NearestTest is null)).IsTrue();
    }

    // ---- The use of each reference ----

    [Test]
    public async Task Chain_TheShareIsTheTypesNamedOverTheTypesVisible()
    {
        var usage = Usage(0.1, Chain());

        var midToCore = usage.References.Single(r => r is { From: "Mid", To: "Core" });
        await Assert.That(midToCore.Used).IsEqualTo(1);
        await Assert.That(midToCore.Visible).IsEqualTo(2);
        await Assert.That(midToCore.Share).IsEqualTo(0.5);
        await Assert.That(midToCore.Status).IsEqualTo("used");
        await Assert.That(usage.References.Single(r => r is { From: "App", To: "Mid" }).Share).IsEqualTo(1.0);

        await Assert.That(usage.Totals.References).IsEqualTo(2);
        await Assert.That(usage.Totals.MedianShare).IsEqualTo(0.75);
        await Assert.That(usage.Totals.Below).IsEqualTo(0);
        await Assert.That(usage.Totals.Unused).IsEqualTo(0);

        // The least used first; Core shows Other, which nobody names.
        await Assert.That(usage.References[0].From).IsEqualTo("Mid");
        var core = usage.Exposure.Single(e => e.Project == "Core");
        await Assert.That((core.Visible, core.Unnamed)).IsEqualTo((2, 1));
        await Assert.That(usage.Exposure.Any(e => e.Project == "Mid")).IsTrue();
        await Assert.That(usage.Exposure.Single(e => e.Project == "Mid").Unnamed).IsEqualTo(0);
    }

    [Test]
    public async Task AReferenceThatNamesNoTypeOfItsDependency_IsUnused()
    {
        var usage = Usage(0.1,
            Code.Library("Used", [], ("A.cs", "namespace Used; public class A { public static int V() => 1; }")),
            Code.Library("Extra", [], ("B.cs", "namespace Extra; public class B1 { } public class B2 { }")),
            Code.Program("App", ["Used", "Extra"], ("Program.cs", "Used.A.V();")));

        var extra = usage.References.Single(r => r is { From: "App", To: "Extra" });
        await Assert.That((extra.Used, extra.Visible, extra.Share)).IsEqualTo((0, 2, 0.0));
        await Assert.That(extra.Status).IsEqualTo("unused");
        await Assert.That(usage.References[0]).IsEqualTo(extra);

        await Assert.That(usage.Totals.References).IsEqualTo(2);
        await Assert.That(usage.Totals.Unused).IsEqualTo(1);
        await Assert.That(usage.Totals.Below).IsEqualTo(1);
        await Assert.That(usage.Totals.MedianShare).IsEqualTo(0.5);
        var exposure = usage.Exposure.Single(e => e.Project == "Extra");
        await Assert.That((exposure.Visible, exposure.Unnamed, exposure.Share)).IsEqualTo((2, 2, 1.0));
    }

    [Test]
    public async Task AReferenceForOneType_IsThinByTheThreshold_AndTheThresholdIsAnOption()
    {
        Code.Project[] projects =
        [
            Code.Library("Lib", [], ("L.cs", "namespace Lib; public class A { public static int V() => 1; } public class B { } public class C { } public class D { }")),
            Code.Program("App", ["Lib"], ("Program.cs", "Lib.A.V();")),
        ];

        var usage = Usage(0.1, projects);
        var row = usage.References.Single();
        await Assert.That((row.Used, row.Visible, row.Share)).IsEqualTo((1, 4, 0.25));
        await Assert.That(usage.Totals.Below).IsEqualTo(0);
        await Assert.That(usage.Totals.Unused).IsEqualTo(0);

        var stricter = Usage(0.3, projects);
        await Assert.That(stricter.Totals.Threshold).IsEqualTo(0.3);
        await Assert.That(stricter.Totals.Below).IsEqualTo(1);
        await Assert.That(stricter.Totals.Unused).IsEqualTo(0);
        await Assert.That(usage.Exposure.Single().Unnamed).IsEqualTo(3);
    }

    [Test]
    public async Task InternalTypes_AreVisibleOnlyToAProjectTheDependencyLetsSeeThem()
    {
        string Lib(string friend) => $$"""
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("{{friend}}")]
            namespace Lib;
            public class A { public static int V() => 1; }
            internal class I { }
            """;
        Code.Project App() => Code.Program("App", ["Lib"], ("Program.cs", "Lib.A.V();"));

        var seen = Usage(0.1, Code.Library("Lib", [], ("L.cs", Lib("App"))), App()).References.Single();
        await Assert.That((seen.Used, seen.Visible, seen.InternalsVisible)).IsEqualTo((1, 2, true));

        var hidden = Usage(0.1, Code.Library("Lib", [], ("L.cs", Lib("Somebody.Else"))), App()).References.Single();
        await Assert.That((hidden.Used, hidden.Visible, hidden.InternalsVisible)).IsEqualTo((1, 1, false));
    }

    [Test]
    public async Task ABaseType_AnInterface_AndAnAttribute_AreNamesToo()
    {
        // No member of App uses anything of Lib, and App names three of its four types: it derives, implements and is marked.
        var usage = Usage(0.1,
            Code.Library("Lib", [], ("L.cs", """
                namespace Lib;
                public class Base { }
                public interface IShape { }
                public sealed class MarkAttribute : System.Attribute { }
                public class Unrelated { }
                """)),
            Code.Program("App", ["Lib"], ("Program.cs", "return;"), ("Types.cs", """
                public class Derived : Lib.Base, Lib.IShape { }
                [Lib.Mark] public class Tagged { }
                """)));

        var row = usage.References.Single();
        await Assert.That((row.Used, row.Visible, row.Status)).IsEqualTo((3, 4, "used"));
    }

    [Test]
    public async Task AHostingStartupThatIsNotAModule_IsNotOne_ItsReferenceIsCountedLikeAnyOther()
    {
        // Another package's startup (Application Insights and the like) is not ours to leave out of the counts.
        var library = Code.Library("Telemetry", [], ("T.cs", """
            [assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(Telemetry.Startup))]
            namespace Telemetry;
            public sealed class Startup { }
            """));
        var usage = Usage(0.1, library, Code.Program("Host", ["Telemetry"], ("Program.cs", "return;")));

        await Assert.That(usage.References.Single().Status).IsNotEqualTo("module");
        await Assert.That(usage.Totals.ByDesign).IsEqualTo(0);
    }

    [Test]
    public async Task AProgramsReferenceToAModuleItComposes_IsByDesign_AndNotCounted()
    {
        var module = Code.Library("Sales", [], ("S.cs", """
            [assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(Sales.SalesModule))]
            namespace Sales;
            public sealed class SalesModule : FusionModules.ModuleBase { }
            """));
        var usage = Usage(0.1, module, Code.Program("Host", ["Sales"], ("Program.cs", "return;")));

        await Assert.That(usage.References.Single().Status).IsEqualTo("module");
        await Assert.That(usage.Totals.ByDesign).IsEqualTo(1);
        await Assert.That(usage.Totals.Unused).IsEqualTo(0);
        await Assert.That(usage.Totals.Below).IsEqualTo(0);
        await Assert.That(usage.Totals.MedianShare).IsNull();
    }

    [Test]
    public async Task ADeclarationInANestedType_OrInGeneratedCode_NamesWhatItDerivesFrom()
    {
        // Mid names Core's Thing in the base type of a nested type, and Other in the base type of a type the build wrote: neither is a top-level type of Mid's own files.
        var projects = new[]
        {
            Core(),
            Code.Library("Mid", ["Core"],
                ("Holder.cs", "namespace Mid; public class Holder { public class Inner : Core.Thing { } }"),
                ("obj/Made.g.cs", "namespace Mid; public class Made : Core.Other { }")),
            Code.Program("App", ["Mid"], ("Program.cs", "return;")),
        };
        var usage = Usage(0.1, projects);

        var row = usage.References.Single(r => r is { From: "Mid", To: "Core" });
        await Assert.That(row.Used).IsEqualTo(2);
        // Holder and Made are the top-level types Mid shows; Inner is inside Holder.
        await Assert.That(usage.Exposure.Single(e => e.Project == "Mid").Visible).IsEqualTo(2);
    }

    [Test]
    public async Task AReferenceThatBringsInAProjectTheDependentNames_IsNeededOnlyTransitively()
    {
        // App names Core's type and none of Mid's: the build flows Core to App through Mid, which is the only reference.
        var projects = new[]
        {
            Core(),
            Code.Library("Mid", ["Core"], ("Wrapper.cs", "namespace Mid; public static class Wrapper { public static int Run() => 1; }")),
            Code.Program("App", ["Mid", "Core"], ("Program.cs", "Core.Thing.Value();")),
        };
        var compiled = Code.Compile(projects);
        var app = compiled.Single(c => c.Name == "App");
        var trimmed = new SourceProject
        {
            Name = app.Name, Path = app.Path, Directory = app.Directory, AssemblyName = app.AssemblyName, Compilation = app.Compilation, Files = app.Files,
            References = ["Mid"],
        };
        var inventory = Code.Inventory(projects);
        var analysis = Analyzer.Measure(
            inventory, Analyzer.HostStates(inventory, new EvaluateOptions { NoInventory = true }), [.. compiled.Where(c => c.Name != "App"), trimmed], "pareto", [], "abc1234", _ => { });
        var usage = ReferenceMeasures.Underused(analysis, 0.1);

        var row = usage.References.Single(r => r is { From: "App", To: "Mid" });
        await Assert.That(row.Used).IsEqualTo(0);
        await Assert.That(row.Status).IsEqualTo("transitive");
        // Mid → Core names nothing either, and App would lose Core with it.
        await Assert.That(usage.References.Single(r => r is { From: "Mid", To: "Core" }).Status).IsEqualTo("transitive");
        await Assert.That(usage.Totals.TransitiveOnly).IsEqualTo(2);
        await Assert.That(usage.Totals.Unused).IsEqualTo(0);
    }

    [Test]
    public async Task TestProjects_DoNotEnterTheUseOfTheReferences()
    {
        var usage = Usage(0.1, [
            .. Chain(),
            Code.Library("Core.Tests", ["Core"], ("T.cs", "namespace T1; public class A { public int V() => Core.Other.Value(); }")),
        ]);

        await Assert.That(usage.References.Count).IsEqualTo(2);
        await Assert.That(usage.References.Any(r => r.From.EndsWith("Tests", StringComparison.Ordinal))).IsFalse();
        // The test names Core.Other, but it is no project's use of it.
        await Assert.That(usage.Exposure.Single(e => e.Project == "Core").Unnamed).IsEqualTo(1);
    }

    // ---- In the report ----

    [Test]
    public async Task TheReport_ShowsBothMeasures_AndTheOldSectionsAreUntouched()
    {
        var document = Code.Evaluation(Chain());
        var markdown = Code.Markdown(document);

        await Assert.That(markdown).Contains("## Radius of a change");
        await Assert.That(markdown).Contains("## Use of the project references");
        await Assert.That(markdown).Contains("| Core | 2 | 1 / 1 | 2 |");
        await Assert.That(markdown).Contains("| Mid | Core | 1 | 2 | 50.0 % |  |");

        // Without them the report is what it was: every other line is in place, and the new ones are whole sections.
        var (radius, underused) = (document.Radius, document.Underused);
        document.Radius = null;
        document.Underused = null;
        var old = Code.Markdown(document);
        document.Radius = radius;
        document.Underused = underused;
        var rest = markdown.Split('\n').ToList();
        foreach (var line in old.Split('\n'))
        {
            var at = rest.IndexOf(line);
            await Assert.That(at).IsGreaterThanOrEqualTo(0);
            rest.RemoveRange(0, at + 1);
        }

        await Assert.That(markdown.Length).IsGreaterThan(old.Length);
    }

    [Test]
    public async Task TwoRuns_GiveTheSameMarkdownAndJson_WithTheNewMeasures()
    {
        Code.Project[] projects = [.. Diamond(), Code.Library("App.Tests", ["App"], ("T.cs", "namespace T; public class A { }"))];
        var first = Code.Evaluation(projects);
        var second = Code.Evaluation(projects);
        second.GeneratedAtUtc = first.GeneratedAtUtc;

        await Assert.That(Code.Markdown(second)).IsEqualTo(Code.Markdown(first));
        await Assert.That(JsonSerializer.Serialize(second, JsonFormat.Options)).IsEqualTo(JsonSerializer.Serialize(first, JsonFormat.Options));
    }

    [Test]
    public async Task TheJson_HoldsTheNewFields_AndAnOldEvaluationWithoutThemIsStillRead()
    {
        var document = Code.Evaluation(Chain());
        var json = JsonSerializer.Serialize(document, JsonFormat.Options);

        await Assert.That(json).Contains("\"radius\"");
        await Assert.That(json).Contains("\"underused\"");
        var read = JsonSerializer.Deserialize<EvaluateDocument>(json, JsonFormat.Options)!;
        await Assert.That(read.Radius!.Totals.LargestRadius).IsEqualTo(2);
        await Assert.That(read.Underused!.References.Count).IsEqualTo(2);

        // One taken before: the fields are absent, the sections are not written, and nothing else changes.
        document.Radius = null;
        document.Underused = null;
        var old = JsonSerializer.Deserialize<EvaluateDocument>(JsonSerializer.Serialize(document, JsonFormat.Options), JsonFormat.Options)!;
        await Assert.That(old.Radius).IsNull();
        await Assert.That(Code.Markdown(old)).DoesNotContain("## Radius of a change");
        await Assert.That(Code.Markdown(old)).DoesNotContain("## Use of the project references");
    }

    [Test]
    public async Task TheDetail_LimitsTheRowsOfTheTables_AndTypesShowsAll()
    {
        var libraries = Enumerable.Range(1, 22).Select(i => Code.Library($"L{i:00}", [], ("L.cs", $"namespace N{i:00}; public class A {{ public static int V() => 1; }} public class B {{ }}"))).ToList();
        var program = Code.Program("App", [.. libraries.Select(l => l.Name)], ("Program.cs", string.Join(" ", Enumerable.Range(1, 22).Select(i => $"N{i:00}.A.V();"))));
        var document = Code.Evaluation([.. libraries, program]);

        await Assert.That(document.Underused!.References.Count).IsEqualTo(22);
        await Assert.That(Code.Markdown(document)).Contains("and 2 more, in the JSON");
        await Assert.That(Code.Markdown(document, "types")).DoesNotContain("more, in the JSON");
        await Assert.That(Code.Markdown(document, "files")).DoesNotContain("more, in the JSON");
    }

    [Test]
    public async Task Compare_ShowsTheNewNumbers_WhenBothEvaluationsHaveThem()
    {
        var before = Code.Evaluation(Chain());
        var after = Code.Evaluation(Diamond());
        var comparison = Evaluate.Compare(before, after);

        await Assert.That(comparison.RadiusBefore!.MeanRadius).IsEqualTo(1.0);
        await Assert.That(comparison.RadiusAfter!.LargestRadius).IsEqualTo(3);
        await Assert.That(comparison.UsageAfter!.References).IsEqualTo(4);
        after.Comparison = comparison;
        await Assert.That(Code.Markdown(after)).Contains("Radius of a change: mean 1 → 1.3");

        // An evaluation taken before the measures has none: nothing is compared.
        before.Radius = null;
        before.Underused = null;
        var without = Evaluate.Compare(before, after);
        await Assert.That(without.RadiusBefore).IsNull();
        await Assert.That(without.UsageAfter).IsNull();
    }

    [Test]
    public async Task UnderusedBelow_TakesAShareAsAFractionOrAPercent()
    {
        await Assert.That(CommandLine.Evaluate().Of(["--underused-below", "0.25"]).UnderusedBelow).IsEqualTo(0.25);
        await Assert.That(CommandLine.Evaluate().Of(["--underused-below", "5%"]).UnderusedBelow).IsEqualTo(0.05);
        await Assert.That(CommandLine.Evaluate().Of([]).UnderusedBelow).IsEqualTo(0.1);
        await Assert.That(() => CommandLine.Evaluate().Of(["--underused-below", "0"])).Throws<Program.UsageException>();
        await Assert.That(() => CommandLine.Evaluate().Of(["--underused-below", "2"])).Throws<Program.UsageException>();
    }
}
