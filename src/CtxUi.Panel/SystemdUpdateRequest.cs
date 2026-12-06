using System.Net.Sockets;

namespace CtxUi.Panel;

internal sealed class SystemdUpdateRequest(bool enabled, string path = "/run/ctx-ui-update.sock")
{
    public bool Available => enabled && OperatingSystem.IsLinux() && Path.Exists(path);

    public async Task QueueAsync(CancellationToken cancellationToken)
    {
        if (!Available)
            throw new InvalidOperationException("The systemd update service is unavailable.");

        using var request = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await request.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken);
    }
}
