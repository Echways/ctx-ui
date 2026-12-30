namespace CtxUi.Core.ApiKeys;

public static class ApiPermissions
{
    public const string Full = "full";
    public const string UsageLog = "usage.log";
    public const string UsageRead = "usage.read";
    public const string ClientsRead = "clients.read";
    public const string ClientsWrite = "clients.write";
    public const string ClientsSecrets = "clients.secrets";
    public const string DevicesRead = "devices.read";
    public const string DevicesWrite = "devices.write";
    public const string InboundsRead = "inbounds.read";
    public const string InboundsWrite = "inbounds.write";
    public const string OAuthRead = "oauth.read";
    public const string OAuthWrite = "oauth.write";
    public const string Extensions = "extensions";

    public static IReadOnlyList<string> Choices { get; } = Array.AsReadOnly<string>(
    [
        UsageLog, UsageRead, ClientsRead, ClientsWrite, ClientsSecrets, DevicesRead, DevicesWrite,
        InboundsRead, InboundsWrite, OAuthRead, OAuthWrite, Extensions
    ]);

    public static string Normalize(string permissions)
    {
        if (permissions.Trim() == Full)
            return Full;

        var selected = permissions.Split(',', StringSplitOptions.TrimEntries);
        if (selected.Any(value => !Choices.Contains(value)))
            throw new DomainException(CoreText.InvalidApiPermissions);

        return string.Join(',', Choices.Where(selected.Contains));
    }
}
