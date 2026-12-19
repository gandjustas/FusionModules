using FusionModules.Tool.Modularize;

namespace FusionModules.Tool.Tests;

/// <summary>
/// The packages a step adds to a new project: those the source project references itself, at the version restored — not the
/// framework's (MyWarehouse's steps listed System.Runtime and System.Linq) and not a dependency of one it references.
/// </summary>
public class PackageAssetsTests
{
    private const string Assets = """
        {
          "targets": {
            "net6.0": {
              "AutoMapper.Extensions.Microsoft.DependencyInjection/11.0.0": { "type": "package", "dependencies": { "AutoMapper": "11.0.0" }, "compile": { "lib/net6.0/AutoMapper.Extensions.Microsoft.DependencyInjection.dll": {} } },
              "AutoMapper/11.0.0": { "type": "package", "dependencies": { "System.Reflection.Emit": "4.7.0" }, "compile": { "lib/netstandard2.1/AutoMapper.dll": {} } },
              "System.Reflection.Emit/4.7.0": { "type": "package", "compile": { "ref/netcoreapp2.0/_._": {} } },
              "System.Collections/4.3.0": { "type": "package", "compile": { "ref/netstandard1.3/System.Collections.dll": {} } },
              "FluentValidation/11.2.2": { "type": "package", "compile": { "lib/net6.0/FluentValidation.dll": {} } },
              "Application/1.0.0": { "type": "project", "compile": { "bin/placeholder/Application.dll": {} } }
            }
          },
          "project": { "frameworks": { "net6.0": { "dependencies": { "AutoMapper.Extensions.Microsoft.DependencyInjection": {}, "FluentValidation": {} } } } }
        }
        """;

    [Test]
    public async Task AnAssemblyOfADependency_IsTheDirectReferenceThatBringsIt()
    {
        var assets = PackageAssets.Parse(Assets);

        await Assert.That(assets.DirectReference("FluentValidation")).IsEqualTo("FluentValidation");
        // AutoMapper comes with the DI extensions the project references: adding AutoMapper 11.0.0 itself brought a new NU1903 on MyWarehouse.
        await Assert.That(assets.DirectReference("AutoMapper")).IsEqualTo("AutoMapper.Extensions.Microsoft.DependencyInjection");
        // The framework's assembly, which no direct reference brings, is no package to add.
        await Assert.That(assets.DirectReference("System.Collections")).IsNull();
        // A project reference is not a package.
        await Assert.That(assets.DirectReference("Application")).IsNull();
        await Assert.That(assets.Versions["FluentValidation"]).IsEqualTo("11.2.2");
    }

    [Test]
    public async Task CentralVersions_AreReadFromDirectoryPackagesProps()
    {
        var root = Path.Combine(Path.GetTempPath(), "fm-repository-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Management on, as MSBuild has it: the property, not the file alone (review A11).
            await File.WriteAllTextAsync(Path.Combine(root, "Directory.Packages.props"), """
                <Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup>
                  <PackageVersion Include="MediatR" Version="12.4.1" />
                  <PackageVersion Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="9.0.2" />
                </ItemGroup></Project>
                """);
            var repository = Repository.Read(root);

            await Assert.That(repository.Central).IsTrue();
            await Assert.That(repository.CentralVersions["mediatr"]).IsEqualTo("12.4.1");
            await Assert.That(repository.CentralVersions.ContainsKey("MediatR.Contracts")).IsFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
