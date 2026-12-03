namespace FusionModules.Tool.Tests;

/// <summary>
/// Tests build through <see cref="ProcessRunner"/> in the test process itself, so the compiler
/// server of its pipe is the test process's: shut down as the tests end, as the tool's Main does.
/// </summary>
public static class CompilerServer
{
    [After(Assembly)]
    public static Task ShutdownAsync() => ProcessRunner.ShutdownCompilerAsync();
}
