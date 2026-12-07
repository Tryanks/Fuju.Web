using System.Net;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>Where <see cref="RemoteBrowserServer"/> listens.</summary>
public sealed class RemoteBrowserOptions
{
    /// <summary>
    /// The address to listen on: the loopback address by default, so that only this computer's browsers can connect.
    /// Another address (<see cref="IPAddress.Any"/>, a network interface's) lets other computers connect; their pages
    /// are not a secure context over plain HTTP.
    /// </summary>
    public IPAddress Address { get; init; } = IPAddress.Loopback;

    /// <summary>The port to listen on; 0, the default, takes a free one (<see cref="RemoteBrowserServer.Port"/>).</summary>
    public int Port { get; init; }
}
