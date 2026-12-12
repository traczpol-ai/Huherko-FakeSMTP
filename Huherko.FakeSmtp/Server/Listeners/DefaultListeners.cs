using System;
using System.Collections.Generic;
using System.Net;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Listeners
{
    /// <summary>
    /// Listenery domyślne wynikające z <see cref="ServerOptions"/> (etap 11a, ADR-030): <c>Port</c>/<c>TlsMode</c>,
    /// <c>ImapPort</c>/<c>ImapTlsMode</c>, <c>Pop3Port</c>/<c>Pop3TlsMode</c> oraz wspólne <c>BindAddress</c>, <c>AllowRemoteConnections</c>,
    /// <c>DisableIPv6</c>. Adres efektywny liczony tak jak robią to serwery upstream.
    /// </summary>
    public static class DefaultListeners
    {
        public static readonly Guid SmtpId = new("00000000-0000-0000-0000-000000000025");
        public static readonly Guid ImapId = new("00000000-0000-0000-0000-000000000143");
        public static readonly Guid Pop3Id = new("00000000-0000-0000-0000-000000000110");

        public const string SmtpName = "Default SMTP";
        public const string ImapName = "Default IMAP";
        public const string Pop3Name = "Default POP3";

        public static bool IsDefaultId(Guid id) => id == SmtpId || id == ImapId || id == Pop3Id;

        public static IPAddress EffectiveAddress(ServerOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options.BindAddress) && IPAddress.TryParse(options.BindAddress, out IPAddress bind))
            {
                return ListenerAddress.Normalize(bind);
            }

            if (!options.DisableIPv6)
            {
                return options.AllowRemoteConnections ? IPAddress.IPv6Any : IPAddress.IPv6Loopback;
            }

            return options.AllowRemoteConnections ? IPAddress.Any : IPAddress.Loopback;
        }

        public static ListenerSpec Smtp(ServerOptions options) => new()
        {
            Id = SmtpId,
            Name = SmtpName,
            Protocol = ListenerProtocol.SMTP,
            BindAddress = null,
            EffectiveAddress = EffectiveAddress(options),
            Port = options.Port,
            TlsMode = options.TlsMode,
            IsDefault = true,
        };

        public static ListenerSpec Imap(ServerOptions options) => options.ImapPort.HasValue
            ? new ListenerSpec
            {
                Id = ImapId,
                Name = ImapName,
                Protocol = ListenerProtocol.IMAP,
                EffectiveAddress = EffectiveAddress(options),
                Port = options.ImapPort.Value,
                TlsMode = options.ImapTlsMode,
                IsDefault = true,
            }
            : null;

        public static ListenerSpec Pop3(ServerOptions options) => options.Pop3Port.HasValue
            ? new ListenerSpec
            {
                Id = Pop3Id,
                Name = Pop3Name,
                Protocol = ListenerProtocol.POP3,
                EffectiveAddress = EffectiveAddress(options),
                Port = options.Pop3Port.Value,
                TlsMode = options.Pop3TlsMode,
                IsDefault = true,
            }
            : null;

        public static IEnumerable<ListenerSpec> All(ServerOptions options)
        {
            yield return Smtp(options);
            var imap = Imap(options);
            if (imap != null) yield return imap;
            var pop3 = Pop3(options);
            if (pop3 != null) yield return pop3;
        }
    }
}
