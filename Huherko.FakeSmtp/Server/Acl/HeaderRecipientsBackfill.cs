using System;
using System.Linq;
using Huherko.FakeSmtp.Data;
using Serilog;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>
    /// O1 (ADR-037): uzupełnia <see cref="DbModel.Message.HeaderRecipients"/> wiadomości zapisanych przed migracją
    /// <c>AddRecipientVisibility</c> (wartość <c>null</c>), czytając nagłówki z <c>Data</c>. Do czasu uzupełnienia
    /// User bez uprawnienia widzi wśród odbiorców koperty tylko własne adresy, więc brak danych niczego nie ujawnia.
    /// Uruchamiane w <c>Startup</c> po <see cref="MessageAclBackfillService"/>; idempotentne.
    /// </summary>
    public static class HeaderRecipientsBackfill
    {
        public const int DefaultBatchSize = 200;

        private static readonly ILogger Log = Serilog.Log.ForContext(typeof(HeaderRecipientsBackfill));

        public static int Run(FakeSmtpDbContext context, int batchSize = DefaultBatchSize)
        {
            ArgumentNullException.ThrowIfNull(context);
            int processed = 0;
            while (true)
            {
                var batch = context.Messages
                    .Where(m => m.HeaderRecipients == null)
                    .OrderBy(m => m.Id)
                    .Take(batchSize)
                    .ToList();
                if (batch.Count == 0)
                {
                    break;
                }

                foreach (var message in batch)
                {
                    try
                    {
                        message.HeaderRecipients = MessageAclDataBuilder.ExtractHeaderRecipients(message.Data);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Nie udało się odczytać nagłówków To/Cc. MessageId: {messageId}", message.Id);
                        message.HeaderRecipients = string.Empty;
                    }
                }

                context.SaveChanges();
                context.ChangeTracker.Clear();
                processed += batch.Count;
            }

            if (processed > 0)
            {
                Log.Information("Uzupełniono adresy nagłówków To/Cc dla {count} wiadomości", processed);
            }

            return processed;
        }
    }
}
