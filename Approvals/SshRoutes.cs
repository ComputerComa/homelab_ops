using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HomelabOps.Approvals;

public sealed record SshRoute(string Host, int Port, string User, string KeyFile, string KnownHostsFile, bool Automatic)
{
    public string Fingerprint => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, RouteJson)));

    private static readonly JsonSerializerOptions RouteJson = new()
    {
        IgnoreReadOnlyProperties = true
    };
}

public sealed partial class SshRoutes(IConfiguration configuration)
{
    public SshRoute? Find(string target, string action)
    {
        if (configuration.GetValue<bool>("SshExecution:Enabled") is false)
            return null;

        var entry = configuration.GetSection("SshExecution:Targets").GetSection(target);
        var mode = entry.GetSection("Actions")[action];
        if (mode is not ("Approval" or "Automatic"))
            return null;

        var host = entry["Host"];
        var user = entry["User"];
        var key = entry["KeyFile"];
        var knownHosts = entry["KnownHostsFile"];
        var port = entry.GetValue("Port", 22);

        if (host is null || !HostPattern().IsMatch(host) || user is null || !UserPattern().IsMatch(user) ||
            user == "root" || port is < 1 or > 65535 ||
            key is null || knownHosts is null || !File.Exists(key) || !File.Exists(knownHosts))
            return null;

        return new SshRoute(host, port, user, key, knownHosts, mode == "Automatic");
    }

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9.-]{0,252}\z")]
    private static partial Regex HostPattern();

    [GeneratedRegex(@"\A[a-z_][a-z0-9_-]{0,31}\z")]
    private static partial Regex UserPattern();
}
