using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Serilog;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>
    /// Fills <see cref="Message.MimeMetadata"/> and <see cref="Message.BodyText"/> of messages stored by a version without these columns.
    /// S11-015: a message without any text (for example only an attachment) has an empty <see cref="Message.BodyText"/>, which is a valid
    /// result. Such messages used to be parsed again at every start, and all of them were loaded into memory at once.
    /// </summary>
    public static class MimeMetadataBackfill
    {
        public const int BatchSize = 50;

        /// <summary>Returns the number of messages that were filled.</summary>
        public static int Run(FakeSmtpDbContext context)
        {
            Guid[] ids = context.Messages.AsNoTracking()
                .Where(m => string.IsNullOrEmpty(m.MimeMetadata) || m.BodyText == null)
                .Select(m => m.Id)
                .ToArray();
            if (ids.Length == 0)
            {
                return 0;
            }

            Log.Logger.Information("Populating MIME metadata for {count} existing messages during startup", ids.Length);
            var mimeProcessingService = new MimeProcessingService();
            int processed = 0;
            foreach (Guid[] batch in ids.Chunk(BatchSize))
            {
                var messages = context.Messages.Where(m => batch.Contains(m.Id)).ToList();
                foreach (Message message in messages)
                {
                    try
                    {
                        var (mimeMetadata, bodyText) = mimeProcessingService.ExtractMimeDataFromMessage(message);
                        message.MimeMetadata = JsonSerializer.Serialize(mimeMetadata);
                        message.BodyText = bodyText ?? "";
                    }
                    catch (Exception ex)
                    {
                        Log.Logger.Warning(ex, "Failed to extract MIME metadata. MessageId: {messageId}, ExceptionType: {exceptionType}",
                            message.Id, ex.GetType().Name);
                        message.MimeMetadata = JsonSerializer.Serialize(new MimeMetadata());
                        message.BodyText = message.Data == null ? "" : Encoding.UTF8.GetString(message.Data);
                    }
                }

                context.SaveChanges();
                foreach (Message message in messages)
                {
                    // Release the raw content before the next batch.
                    context.Entry(message).State = EntityState.Detached;
                }

                processed += batch.Length;
                Log.Logger.Information("Processed {processed}/{total} messages", processed, ids.Length);
            }

            return processed;
        }
    }
}
