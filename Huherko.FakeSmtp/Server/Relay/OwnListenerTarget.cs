using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Listeners;

namespace Huherko.FakeSmtp.Server.Relay
{
    /// <summary>
    /// Recognises a relay target that is this server's own SMTP listener. Checked when a rule is saved (S11-031) and again before
    /// every delivery, because listeners, addresses and DNS can change after the rule was saved.
    /// </summary>
    internal static class OwnListenerTarget
    {
        public static string Message(string host, int port) =>
            $"Relay target {host}:{port} is this server's own SMTP listener. Relaying to itself would loop; choose a different target server in the relay rule.";

        public static bool Matches(ListenerManager listeners, string host, int port)
        {
            IPEndPoint[] own;
            try { own = listeners?.GetEndpoints(ListenerProtocol.SMTP) ?? Array.Empty<IPEndPoint>(); }
            catch { return false; }
            return Matches(own, host, port);
        }

        internal static bool Matches(IPEndPoint[] own, string host, int port)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return false;
            }

            var sameStrongPort = own.Where(e => e.Port == port).ToList();
            if (sameStrongPort.Count == 0)
            {
                return false;
            }

            IPAddress[] targets;
            try
            {
                targets = IPAddress.TryParse(host, out var literal) ? new[] { literal } : Dns.GetHostAddresses(host);
            }
            catch
            {
                return false; // unresolvable: the connection will fail by itself
            }

            var local = NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address)).Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToHashSet();
            foreach (var t0 in targets)
            {
                IPAddress t = t0.IsIPv4MappedToIPv6 ? t0.MapToIPv4() : t0;
                bool isLocal = IPAddress.IsLoopback(t) || local.Contains(t);
                if (!isLocal)
                {
                    continue;
                }

                foreach (var e in sameStrongPort)
                {
                    IPAddress l = e.Address.IsIPv4MappedToIPv6 ? e.Address.MapToIPv4() : e.Address;
                    if (IPAddress.Any.Equals(l) || IPAddress.IPv6Any.Equals(l) || l.Equals(t) || (IPAddress.IsLoopback(l) && IPAddress.IsLoopback(t)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
