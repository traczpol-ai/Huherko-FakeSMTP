using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Huherko.FakeSmtp.Server.Listeners
{
    /// <summary>Adresy przypisane do interfejsów tej maszyny i dostępność IPv6 (wydzielone dla testów).</summary>
    public interface ILocalAddressProvider
    {
        IReadOnlyCollection<IPAddress> GetLocalAddresses();

        bool IsIPv6Available();

        /// <summary>Próbny <c>bind()</c> (bez <c>listen()</c>); <c>null</c> = się udał, inaczej opis błędu.</summary>
        string TryBind(IPAddress address, int port);
    }

    public sealed class LocalAddressProvider : ILocalAddressProvider
    {
        public IReadOnlyCollection<IPAddress> GetLocalAddresses()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus != OperationalStatus.Down)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(u => ListenerAddress.Normalize(u.Address))
                    .ToList();
            }
            catch (NetworkInformationException)
            {
                return Array.Empty<IPAddress>();
            }
        }

        public bool IsIPv6Available() => ImapServer.IsIPv6Available();

        public string TryBind(IPAddress address, int port)
        {
            try
            {
                using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                if (address.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    socket.DualMode = ListenerAddress.IsWildcard(address);
                }

                if (!OperatingSystem.IsWindows())
                {
                    // Jak TcpListener w .NET na Unix: SO_REUSEADDR nie pozwala zająć portu z aktywnym LISTEN,
                    // ale nie blokuje próby przez połączenia w TIME_WAIT. Na Windows oznaczałoby kradzież portu.
                    socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                }
                else
                {
                    socket.ExclusiveAddressUse = true;
                }

                socket.Bind(new IPEndPoint(address, port));
                return null;
            }
            catch (SocketException e)
            {
                return $"{e.SocketErrorCode}: {e.Message}";
            }
        }
    }
}
