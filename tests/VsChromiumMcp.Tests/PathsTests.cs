using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using VsChromiumMcp.Shared;

namespace VsChromiumMcp.Tests;

public class PathsTests {
    [Fact]
    public void Names_HoldAHashOfTheUser() {
        using var identity = WindowsIdentity.GetCurrent();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.User!.Value)))[..8];

        Assert.StartsWith($"VsChromiumMcp.Daemon.{hash}", Paths.PipeName, StringComparison.Ordinal);
        Assert.StartsWith($@"Global\VsChromiumMcp.Daemon.SingleInstance.{hash}", Paths.MutexName, StringComparison.Ordinal);
    }
}
