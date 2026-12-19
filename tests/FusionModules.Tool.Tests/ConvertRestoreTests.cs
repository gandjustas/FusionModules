namespace FusionModules.Tool.Tests;

/// <summary>
/// A solution that does not restore is said, not converted as if its services did not reference FusionModules:
/// the eShop bench on Linux took every service as "not taken" and exited 0, nothing written.
/// </summary>
public class ConvertRestoreTests
{
    private static InventoryDocument Before(bool restoreFailed, string? resolved) => new()
    {
        Hosts = [new HostInfo { Service = "basket", Project = "src/Basket.API/Basket.API.csproj" }],
        Projects = [new ProjectInfo { Path = "src/Basket.API/Basket.API.csproj", Name = "Basket.API", PackageReferences = [new PackageInfo { Id = "FusionModules", Requested = "0.8.0", Resolved = resolved }] }],
        Errors = restoreFailed ? [new InventoryError { Stage = "restore", Subject = "src/ClientApp/ClientApp.csproj", Message = "error NETSDK1147: To build this project, the following workloads must be installed: maui-ios" }] : [],
    };

    [Test]
    public async Task AFailedRestore_WithFusionModulesUnresolved_IsAFailure_NamingTheRestoreError()
    {
        var failures = Converter.NotRestored(Before(restoreFailed: true, resolved: null));

        await Assert.That(failures).Count().IsEqualTo(1);
        await Assert.That(failures[0]).Contains("src/Basket.API/Basket.API.csproj");
        await Assert.That(failures[0]).Contains("NETSDK1147");
    }

    [Test]
    [Arguments(false, null)]
    [Arguments(true, "0.8.0")]
    public async Task ARestoreThatGaveTheServicesTheirPackage_OrNoRestoreError_StopsNothing(bool restoreFailed, string? resolved)
    {
        await Assert.That(Converter.NotRestored(Before(restoreFailed, resolved))).IsEmpty();
    }
}
