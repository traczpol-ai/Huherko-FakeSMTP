using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Serilog;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>Wynik uzupełniania pól ACL.</summary>
    public sealed record MessageAclBackfillResult(int Processed, int Complete, int WithGaps);

    /// <summary>
    /// Uzupełnia pola ACL wiadomości zapisanych przed etapem 5a (<see cref="MessageAclDataSource.Pending"/>), na ile
    /// pozwalają dane: koperta z <c>From</c>/<c>To</c>/<c>DeliveredTo</c>, nagłówki z <c>Data</c>, IP i HELO z
    /// zachowanej <see cref="Session"/>. Lokalny endpoint i SMTP AUTH nigdy nie były zapisywane, więc zawsze są
    /// oznaczane jako brak. Idempotentne: przetworzone wiersze dostają <see cref="MessageAclDataSource.Backfilled"/>.
    /// Uruchamiane w <c>Startup</c> zaraz po migracjach, zanim ruszy serwer SMTP i przycinanie sesji (ADR-021).
    /// </summary>
    public static class MessageAclBackfillService
    {
        public const int DefaultBatchSize = 200;

        private static readonly ILogger Log = Serilog.Log.ForContext(typeof(MessageAclBackfillService));

        public static MessageAclBackfillResult Run(FakeSmtpDbContext context, int batchSize = DefaultBatchSize)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (batchSize <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(batchSize));
            }

            int total = context.Messages.Count(m => m.AclDataSource == MessageAclDataSource.Pending);
            if (total == 0)
            {
                return new MessageAclBackfillResult(0, 0, 0);
            }

            Log.Information("Uzupełnianie pól ACL dla {count} istniejących wiadomości", total);

            int processed = 0, complete = 0, withGaps = 0;
            while (true)
            {
                List<Message> batch = context.Messages
                    .Include(m => m.Session)
                    .Include(m => m.Recipients)
                    .Where(m => m.AclDataSource == MessageAclDataSource.Pending)
                    .OrderBy(m => m.ImapUid)
                    .ThenBy(m => m.Id)
                    .Take(batchSize)
                    .ToList();

                if (batch.Count == 0)
                {
                    break;
                }

                foreach (Message message in batch)
                {
                    try
                    {
                        Backfill(message);
                    }
                    catch (Exception ex)
                    {
                        // Jedna uszkodzona wiadomość nie może zatrzymać startu ani pętlić backfillu.
                        Log.Warning(ex, "Nie udało się uzupełnić pól ACL. MessageId: {messageId}", message.Id);
                        MessageAclDataBuilder.Populate(message, new MessageAclInput { Source = MessageAclDataSource.Backfilled });
                    }

                    if (message.AclDataGaps == MessageAclDataGaps.None)
                    {
                        complete++;
                    }
                    else
                    {
                        withGaps++;
                    }
                }

                context.SaveChanges();
                context.ChangeTracker.Clear();
                processed += batch.Count;
                Log.Information("Pola ACL: {processed}/{total}", processed, total);
            }

            Log.Information("Uzupełniono pola ACL. Wiadomości: {processed}, z brakami: {withGaps}", processed, withGaps);
            return new MessageAclBackfillResult(processed, complete, withGaps);
        }

        /// <summary>Wylicza pola ACL jednej wiadomości z danych historycznych.</summary>
        public static void Backfill(Message message)
        {
            MessageAclDataBuilder.Populate(message, BuildInput(message));
            if (message.To != null && message.From == null)
            {
                // Odbiorcy znani, ale nadawca z koperty nie został zapisany: to brak, a nie pusty nadawca <>.
                message.AclDataGaps |= MessageAclDataGaps.EnvelopeSender;
            }
        }

        private static MessageAclInput BuildInput(Message message)
        {
            // Upstream zapisuje MAIL FROM w From i wszystkie RCPT w To (oba z zdekodowanym Punycode). To == null
            // oznacza brak danych koperty; pusty From przy znanym To to pusty nadawca <>.
            bool envelopeKnown = message.To != null;
            System.Net.IPAddress clientAddress = AclAddressNormalizer.ParseIp(message.Session?.ClientAddress);

            return new MessageAclInput
            {
                Source = MessageAclDataSource.Backfilled,
                Data = message.Data,
                EnvelopeKnown = envelopeKnown,
                EnvelopeFrom = message.From,
                EnvelopeRecipients = MessageAclDataBuilder.SplitLegacyAddressList(message.To),
                DeliveredTo = MessageAclDataBuilder.SplitLegacyAddressList(message.DeliveredTo ?? message.To),
                ConnectionKnown = message.Session != null && clientAddress != null,
                ClientAddress = clientAddress,
                ClientName = message.Session?.ClientName,
                LocalEndpointKnown = false,
                AuthenticationKnown = false,
            };
        }
    }
}
