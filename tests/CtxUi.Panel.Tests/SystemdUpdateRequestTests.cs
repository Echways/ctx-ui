using System.Net.Sockets;

namespace CtxUi.Panel.Tests;

public class SystemdUpdateRequestTests
{
    [Fact]
    public async Task An_enabled_service_sends_a_connection_without_a_payload()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "update.sock");
            using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(1);

            var ct = TestContext.Current.CancellationToken;
            var disabled = new SystemdUpdateRequest(false, path);
            Assert.False(disabled.Available);
            await Assert.ThrowsAsync<InvalidOperationException>(() => disabled.QueueAsync(ct));

            var enabled = new SystemdUpdateRequest(true, path);
            Assert.True(enabled.Available);
            await enabled.QueueAsync(ct);
            using var request = await listener.AcceptAsync(ct);
            Assert.Equal(0, await request.ReceiveAsync(new byte[1], SocketFlags.None, ct));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
