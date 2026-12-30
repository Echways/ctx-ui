namespace CtxUi.Builder.BlackBoxTests;

internal static class BuilderEnvironment
{
    public const string Requirements =
        "Set CTXUI_BINARY to a ctx-ui server binary and run a Docker Engine 29 or newer to run the builder flow tests";

    private const string BinaryVariable = "CTXUI_BINARY";
    private const int MinimumDockerMajorVersion = 29;

    private static readonly Lazy<bool> DockerIsReady = new(CheckDocker);

    public static bool Ready =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(BinaryVariable)) && DockerIsReady.Value;

    public static bool PanelBinaryIsSet => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(BinaryVariable));

    public static string Root { get; } = FindRoot();

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CtxUi.slnx")))
            directory = directory.Parent;
        return directory?.FullName ??
               throw new InvalidOperationException(
                   "The repository root with CtxUi.slnx was not found above the test output");
    }

    private static bool CheckDocker()
    {
        try
        {
            var result = Shell.TryRunAsync("docker", ["version", "--format", "{{.Server.Version}}"],
                limit: TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            return result.Code == 0 && int.TryParse(result.Output.Trim().Split('.')[0], out var major) &&
                   major >= MinimumDockerMajorVersion;
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or TimeoutException)
        {
            return false;
        }
    }
}
