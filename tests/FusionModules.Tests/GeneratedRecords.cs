namespace FusionModules.Generated.FusionModules_Tests;

// What ModuleRecordsGenerator declares in a module, by hand: the runtime reads its records by name.
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
internal sealed class ModuleRegistrationAttribute(string service, string serviceIdentity, string implementation, string implementationIdentity, string spellings, string via) : Attribute
{
    public string[] Values { get; } = [service, serviceIdentity, implementation, implementationIdentity, spellings, via];
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
internal sealed class ModuleCallAttribute(string from, string to, string toAssembly) : Attribute
{
    public string[] Values { get; } = [from, to, toAssembly];
}
