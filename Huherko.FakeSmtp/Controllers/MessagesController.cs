using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.ApiModel;
using System.Linq.Dynamic.Core;
using Microsoft.EntityFrameworkCore;
using Message = Huherko.FakeSmtp.DbModel.Message;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Search;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using NSwag.Annotations;
using Huherko.FakeSmtp.Server.Settings;
using Org.BouncyCastle.Cms;
using StreamLib;
using System.Text;
using Rnwood.SmtpServer;
using Microsoft.AspNetCore.Http;
using MimeKit;
using HtmlAgilityPack;
using Serilog;
using LinqKit;

namespace Huherko.FakeSmtp.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [UseEtagFilterAttribute]
    public class MessagesController : Controller
    {
        private readonly ILogger log = Log.ForContext<MessagesController>();
        
        public MessagesController(IMessagesRepository messagesRepository, IFakeSmtpServer server, MimeProcessingService mimeProcessingService, IMessageAccessService accessService,
            Microsoft.Extensions.Options.IOptionsMonitor<Huherko.FakeSmtp.Server.Settings.ServerOptions> serverOptions = null,
            Huherko.FakeSmtp.Server.Audit.IAuditLog audit = null,
            Huherko.FakeSmtp.Server.Mail.IUserFolderService userFolders = null)
        {
            this.userFolders = userFolders;
            this.audit = audit ?? Huherko.FakeSmtp.Server.Audit.NullAuditLog.Instance;
            this.messagesRepository = messagesRepository;
            this.server = server;
            this.mimeProcessingService = mimeProcessingService;
            this.accessService = accessService;
            this.serverOptions = serverOptions;
        }

        /// <summary>Etap 10c: tylko dla <c>DisableMessageSanitisation</c> (działa wyłącznie dla Administratora).</summary>
        private readonly Microsoft.Extensions.Options.IOptionsMonitor<Huherko.FakeSmtp.Server.Settings.ServerOptions> serverOptions;

        private readonly IMessageAccessService accessService;
        private readonly Huherko.FakeSmtp.Server.Mail.IUserFolderService userFolders;
        private readonly Huherko.FakeSmtp.Server.Audit.IAuditLog audit;
        private AccessPrincipal accessPrincipal;

        /// <summary>
        /// Zakres ACL zalogowanego użytkownika (etap 6, ADR-023), ładowany raz na żądanie. Każdy odczyt i zmiana
        /// wiadomości w tym kontrolerze idzie przez metody repozytorium <c>*InScope</c> z tym principalem.
        /// </summary>
        private async Task<AccessPrincipal> GetAccessPrincipal() =>
            accessPrincipal ??= await accessService.GetPrincipalAsync(User);

        private const long MaxEmbeddedCidImageBytes = 5 * 1024 * 1024;
        private const long MaxEmbeddedCidImagesTotalBytes = 20 * 1024 * 1024;
        private readonly IMessagesRepository messagesRepository;
        private readonly IFakeSmtpServer server;
        private readonly MimeProcessingService mimeProcessingService;

        /// <summary>
        /// Returns all new messages in the INBOX folder since the provided message ID. Returns only the summary without message content.
        /// </summary>
        /// <param name="lastSeenMessageId">If not specified all recently received messages will be returned up to the page limit.</param>
        /// <param name="mailboxName">Mailbox name. If not specified, defaults to the mailboxName with name 'Default'</param>
        /// <param name="pageSize">Max number of messages to retrieve. The most recent X are returned.</param>
        /// <returns></returns>
        [HttpGet("new")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MessageSummary[]), Description = "")]
        public async Task<MessageSummary[]> GetNewSummaries(Guid? lastSeenMessageId, string mailboxName = MailboxOptions.DEFAULTNAME, int pageSize = 50)
        {
            AccessPrincipal principal = await GetAccessPrincipal();
            MessageSummary[] summaries = messagesRepository.GetMessageSummariesInScope(principal, mailboxName, MailboxFolder.INBOX)
                .OrderByDescending(m => m.ReceivedDate)
                .ThenByDescending(m => m.Id)
                .AsEnumerable()
                .TakeWhile(m => m.Id != lastSeenMessageId)
                .Select(m => RecipientVisibility.Apply(new MessageSummary(m), principal, m.HeaderRecipients))
                .Take(pageSize)
                .ToArray();
            await AuditAdminListAsync(principal, summaries.Select(m => m.Id), mailboxName, MailboxFolder.INBOX);
            return summaries;
        }

        /// <summary>
        /// Kolumny, po których wolno sortować listę (etap 7): nazwa z API → właściwość projekcji. Inna wartość = 400,
        /// zamiast przekazywać dowolny tekst do Dynamic LINQ.
        /// </summary>
        private static readonly Dictionary<string, string> SortColumns = new(StringComparer.OrdinalIgnoreCase)
        {
            ["receivedDate"] = nameof(DbModel.Projections.MessageSummaryProjection.ReceivedDate),
            ["from"] = nameof(DbModel.Projections.MessageSummaryProjection.From),
            ["to"] = nameof(DbModel.Projections.MessageSummaryProjection.To),
            ["subject"] = nameof(DbModel.Projections.MessageSummaryProjection.Subject),
            ["attachmentCount"] = nameof(DbModel.Projections.MessageSummaryProjection.AttachmentCount),
            ["isUnread"] = nameof(DbModel.Projections.MessageSummaryProjection.IsUnread),
            ["isRelayed"] = nameof(DbModel.Projections.MessageSummaryProjection.IsRelayed),
            ["deliveredTo"] = nameof(DbModel.Projections.MessageSummaryProjection.DeliveredTo),
        };

        /// <summary>Największy dozwolony rozmiar strony.</summary>
        public const int MaxPageSize = 1000;

        /// <summary>
        /// Returns a list of message summaries including basic details but not the content.
        /// Etap 7 (ADR-024): opcjonalne kryteria strukturalne (Basic: from, to, subject, messageId; Advanced: cc,
        /// receivedFrom, receivedTo, sourceIp, listener, hasAttachments, mailFrom, rcptTo) łączone przez AND z
        /// <paramref name="searchTerms"/>. Kolejność: zakres ACL → mailbox/folder → filtry → sortowanie → stronicowanie;
        /// <c>RowCount</c> i <c>PageCount</c> obejmują wyłącznie wiadomości w zakresie użytkownika.
        /// Niepoprawne kryterium, kolumna sortowania albo stronicowanie = 400 z listą pól.
        /// </summary>
        /// <param name="searchTerms">Case insensitive term to search for in subject, from, to, cc, body content, and attachment filenames</param>
        /// <param name="mailboxName">Mailbox name. If not specified, defaults to the mailboxName with name 'Default'</param>
        /// <param name="folderName">Folder name (INBOX, Sent). If not specified, returns all messages in mailbox</param>
        /// <param name="sortColumn">Property name from response type to sort by</param>
        /// <param name="sortIsDescending">True if sort should be descending</param>
        /// <param name="page">Page number to retrieve</param>
        /// <param name="pageSize">Max number of items to retrieve</param>
        /// <param name="search">Structured search criteria (all optional, combined with AND)</param>
        /// <returns></returns>
        [HttpGet]
        [InvalidSearchQueryFilter]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ApiModel.PagedResult<MessageSummary>), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.BadRequest, typeof(ValidationProblemDetails), Description = "Invalid search, sort or paging parameters")]
        public async Task<ApiModel.PagedResult<MessageSummary>> GetSummaries(string searchTerms, string mailboxName = MailboxOptions.DEFAULTNAME, string folderName = MailboxFolder.INBOX, string sortColumn = "receivedDate",
            bool sortIsDescending = true, int page = 1,
            int pageSize = 5, [FromQuery] MessageSearchQuery search = null)
        {
            var errors = new Dictionary<string, string[]>();
            AccessPrincipal principal = await GetAccessPrincipal();
            System.Linq.Expressions.Expression<Func<Message, bool>> filter = null;
            if (search != null && !search.TryBuildPredicate(principal, out filter, out IDictionary<string, string[]> searchErrors))
            {
                foreach (var error in searchErrors) errors[error.Key] = error.Value;
            }

            if (!SortColumns.TryGetValue(string.IsNullOrWhiteSpace(sortColumn) ? "receivedDate" : sortColumn.Trim(), out string sortProperty))
            {
                errors["sortColumn"] = new[] { "Allowed columns: " + string.Join(", ", SortColumns.Keys) + "." };
            }

            if (page < 1)
            {
                errors["page"] = new[] { "The page number starts at 1." };
            }

            if (pageSize < 1 || pageSize > MaxPageSize)
            {
                errors["pageSize"] = new[] { $"The page size must be between 1 and {MaxPageSize}." };
            }

            if (errors.Count > 0)
            {
                throw new InvalidSearchQueryException(errors);
            }

            if (!principal.CanViewAllRecipients)
            {
                // O1 (ADR-037): sortowanie po kolumnach koperty zdradzałoby kolejność ukrytych adresów; dla User bez
                // uprawnienia sortujemy po adresach z nagłówków To/Cc.
                if (sortProperty == nameof(DbModel.Projections.MessageSummaryProjection.To)
                    || sortProperty == nameof(DbModel.Projections.MessageSummaryProjection.DeliveredTo))
                {
                    sortProperty = nameof(DbModel.Projections.MessageSummaryProjection.HeaderRecipients);
                }

                if (!string.IsNullOrEmpty(searchTerms))
                {
                    // Wyszukiwanie tekstowe po widocznych odbiorcach zamiast całej koperty (O1, ADR-037).
                    string termLower = searchTerms.ToLower();
                    var visibleRecipient = RecipientVisibility.VisibleRecipientContains(principal, termLower, deliveredOnly: false);
                    System.Linq.Expressions.Expression<Func<Message, bool>> textFilter = m =>
                        m.Subject.ToLower().Contains(termLower) ||
                        m.From.ToLower().Contains(termLower) ||
                        (m.MimeMetadata != null && m.MimeMetadata.ToLower().Contains(termLower)) ||
                        (m.BodyText != null && m.BodyText.ToLower().Contains(termLower));
                    textFilter = textFilter.Or(visibleRecipient);
                    filter = filter == null ? textFilter : filter.And(textFilter);
                    searchTerms = null;
                }
            }

            // ADR-005: scope → mailbox/folder → wyszukiwanie → sortowanie → stronicowanie; RowCount liczony po zakresie.
            IQueryable<DbModel.Projections.MessageSummaryProjection> query;
            if (userFolders != null && principal.UserId != null)
            {
                // ADR-058: folder jest indywidualnym folderem użytkownika (ścieżka, np. "Projekty/Alfa"; dawne INBOX i Sent też działają).
                UserFolder folder = await userFolders.ResolveAsync(principal.UserId.Value, folderName, HttpContext.RequestAborted);
                query = folder == null
                    ? Enumerable.Empty<DbModel.Projections.MessageSummaryProjection>().AsQueryable()
                    : messagesRepository.GetMessageSummariesInUserFolder(principal, mailboxName, folder, filter);
            }
            else
            {
                query = messagesRepository.GetMessageSummariesInScope(principal, mailboxName, folderName, filter);
            }

            if (!string.IsNullOrEmpty(searchTerms))
            {
                var searchTermsLower = searchTerms.ToLower();
                
                // Enhanced search using database fields - no need for message limits
                query = query.Where(m => 
                    // Basic fields
                    m.Subject.ToLower().Contains(searchTermsLower) ||
                    m.From.ToLower().Contains(searchTermsLower) ||
                    m.To.ToLower().Contains(searchTermsLower) ||
                    // Extended fields from database - need to access them through the Message entity
                    (m.MimeMetadata != null && m.MimeMetadata.ToLower().Contains(searchTermsLower)) ||
                    (m.BodyText != null && m.BodyText.ToLower().Contains(searchTermsLower))
                );
            }

            // Stabilna kolejność przy równych wartościach (stronicowanie bez duplikatów i dziur między stronami).
            query = query.OrderBy(sortProperty + (sortIsDescending ? " DESC" : "") + ", Id" + (sortIsDescending ? " DESC" : ""));

            // O1 (ADR-037): adresy koperty niewidoczne dla User bez uprawnienia są usuwane z To i DeliveredTo.
            // QA-003: COUNT + one page in SQL; the visibility mapping runs only for the rows of the requested page.
            var paged = query.GetPaged(page, pageSize, m => m.Id,
                m => RecipientVisibility.Apply(new MessageSummary(m), principal, m.HeaderRecipients));
            await AuditAdminListAsync(principal, paged.Results.Select(m => m.Id), mailboxName, folderName);
            return paged;
        }

        /// <summary>ADR-082, ADR-088: lista zwrócona dowolnemu kontu to jeden wpis zbiorczy na folder w oknie czasowym, nie wpis na pozycję.</summary>
        private Task AuditAdminListAsync(AccessPrincipal principal, IEnumerable<Guid> ids, string mailboxName, string folderName) =>
            Huherko.FakeSmtp.Server.Audit.MessageReadAudit.RecordAsync(accessService, audit, principal, ids.ToArray(),
                Huherko.FakeSmtp.Server.Audit.MessageReadAudit.Kinds.List, $"{mailboxName}|{folderName}");

        /// <summary>
        /// Liczniki wiadomości (wszystkie i nieprzeczytane) per mailbox i folder, liczone wyłącznie w zakresie ACL
        /// zalogowanego użytkownika (etap 7, ADR-024). Zawiera tylko mailboxy i foldery, które użytkownik widzi
        /// w <c>GET /api/mailboxes</c> i <c>GET /api/messages/folders</c>.
        /// </summary>
        [HttpGet("counts")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(DbModel.Projections.MailboxCountsProjection[]), Description = "")]
        public async Task<DbModel.Projections.MailboxCountsProjection[]> GetCounts()
        {
            AccessPrincipal principal = await GetAccessPrincipal();
            if (userFolders != null && principal.UserId != null)
            {
                await userFolders.ListAsync(principal.UserId.Value, HttpContext.RequestAborted); // tworzy foldery systemowe przy pierwszym użyciu
            }

            return messagesRepository.GetMessageCountsInScope(principal).ToArray();
        }

        private async Task<Message> GetDbMessage(Guid id, bool tracked)
        {
            // Brak wiadomości i wiadomość spoza zakresu dają tę samą odpowiedź 404 (ADR-005).
            AccessPrincipal principal = await GetAccessPrincipal();
            Message found = (await this.messagesRepository.TryGetMessageInScope(id, principal, tracked)) ??
                   throw new FileNotFoundException($"Message with id {id} was not found.");

            // ADR-082, ADR-088: każdy odczyt wiadomości zostawia ślad w audycie (z oknem anty-spamowym).
            await Huherko.FakeSmtp.Server.Audit.MessageReadAudit.RecordAsync(accessService, audit, principal, new[] { id },
                Huherko.FakeSmtp.Server.Audit.MessageReadAudit.Kinds.View);
            if (!tracked)
            {
                // ADR-091: Bcc headers only for those who may see all recipients. Never on a tracked entity: it would be saved.
                found.Data = HiddenRecipientHeaders.ForPrincipal(found.Data, principal);
            }

            return found;
        }

        /// <summary>
        /// Returns the full message details for a message.
        /// </summary>
        /// <param name="id">The message ID to get.</param>
        /// <returns></returns>
        [HttpGet("{id}")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(ApiModel.Message), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist")]
        public async Task<ApiModel.Message> GetMessage(Guid id)
        {
            Message dbMessage = await GetDbMessage(id, false);
            return RecipientVisibility.Apply(new ApiModel.Message(dbMessage), await GetAccessPrincipal(), dbMessage.HeaderRecipients);
        }

        private const int MAX_ATTACHMENT_SIZE = 10 * 1024 * 1024; // 10 MB per file
        
        /// <summary>S11-014: an attachment above the limit is an error of the request (400), not of the server.</summary>
        private ActionResult FindTooLargeAttachment(List<IFormFile> attachments)
        {
            IFormFile tooLarge = attachments?.FirstOrDefault(a => a.Length > MAX_ATTACHMENT_SIZE);
            return tooLarge == null
                ? null
                : BadRequest(new ProblemDetails
                {
                    Title = "Attachment too large",
                    Detail = $"Attachment '{tooLarge.FileName}' exceeds maximum size of {MAX_ATTACHMENT_SIZE / (1024 * 1024)} MB",
                });
        }

        private async Task<List<Server.AttachmentInfo>> ProcessAttachments(List<IFormFile> attachments)
        {
            if (attachments == null || attachments.Count == 0)
            {
                return null;
            }

            var attachmentInfos = new List<Server.AttachmentInfo>();
            foreach (var file in attachments)
            {
                // Validate file size
                if (file.Length > MAX_ATTACHMENT_SIZE)
                {
                    throw new ArgumentException($"Attachment '{file.FileName}' exceeds maximum size of {MAX_ATTACHMENT_SIZE / (1024 * 1024)} MB");
                }

                var memoryStream = new MemoryStream();
                try
                {
                    await file.CopyToAsync(memoryStream);
                    memoryStream.Position = 0;
                    
                    attachmentInfos.Add(new Server.AttachmentInfo
                    {
                        FileName = file.FileName,
                        ContentType = file.ContentType ?? "application/octet-stream",
                        Content = memoryStream
                    });
                }
                catch (Exception ex) when (ex is IOException || ex is ArgumentException)
                {
                    // Clean up on error
                    memoryStream.Dispose();
                    foreach (var info in attachmentInfos)
                    {
                        info.Content?.Dispose();
                    }
                    log.Error(ex, "Failed to process attachment: {fileName}", file.FileName);
                    throw;
                }
            }
            return attachmentInfos;
        }

        /// <summary>
        /// Replies to the message with the specified ID using the configured relay SMTP server.
        /// Accepts either text/html (for body only) or multipart/form-data (for body with optional attachments).
        /// </summary>
        /// <param name="id">The Id of the message to reply to</param>
        /// <param name="to">List of email addresses separated by commas</param>
        /// <param name="cc">List of email addresses separated by commas</param>
        /// <param name="bcc">List of email addresses separated by commas</param>
        /// <param name="from">Email address</param>
        /// <param name="deliverToAll">True if the message should be delivered to the CC and BCC recipients in addition to the TO recipients. When false, the message is only delivered to the TO recipients, but the message headers will show the specified other recipients.</param>
        /// <param name="subject">The subject of message</param>
        /// <param name="bodyHtml">HTML body content (when using multipart/form-data, or as body when using text/html)</param>
        /// <param name="attachments">Optional files to attach (when using multipart/form-data)</param>
        /// <returns></returns>
        [HttpPost("{id}/reply")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.AdminOnlyPolicy)] // etap 4
        [Consumes("text/html", "multipart/form-data")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(void), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist")]
        [SwaggerResponse(System.Net.HttpStatusCode.InternalServerError, typeof(void), Description = "If message fails to send.")]
        [SwaggerResponse(System.Net.HttpStatusCode.Conflict, typeof(ProblemDetails), Description = "If external relay and delivery are disabled or not configured.")]
        public async Task<IActionResult> Reply(
            Guid id, 
            string to, 
            string cc, 
            string bcc, 
            string from, 
            bool deliverToAll, 
            string subject, 
            [FromForm] string bodyHtml = null,
            [FromForm] List<IFormFile> attachments = null)
        {
            // Handle different content types
            if (HttpContext.Request.ContentType?.StartsWith("text/html") == true)
            {
                bodyHtml = await HttpContext.Request.Body.ReadStringAsync(Encoding.UTF8);
            }

            var origMessage = new ApiModel.Message(await GetDbMessage(id, false));
            var origMessageId = origMessage.Headers.FirstOrDefault(h => h.Name.Equals("Message-Id", StringComparison.OrdinalIgnoreCase))?.Value ?? "";


            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["References"] = (
                origMessageId
                + " " +
                origMessage.Headers.FirstOrDefault(h => h.Name.Equals("References"))?.Value ?? "").Trim();

            if (!string.IsNullOrEmpty(origMessageId))
            {
                headers["In-Reply-To"] = origMessageId;
            }

            var toRecips = to?.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
            var ccRecips = cc?.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
            var bccRecips = bcc?.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

            List<string> envelopeRecips = deliverToAll ? [.. toRecips, .. ccRecips, .. bccRecips] : [.. toRecips];

            // Process attachments if provided
            if (FindTooLargeAttachment(attachments) is ActionResult tooLarge)
            {
                return tooLarge;
            }

            var attachmentInfos = await ProcessAttachments(attachments);

            try
            {
                this.server.Send(headers,
                    toRecips,
                    ccRecips,
                    from, envelopeRecips.Distinct().ToArray(), subject, bodyHtml, attachmentInfos);
            }
            catch (Huherko.FakeSmtp.Server.Relay.ExternalDeliveryDisabledException e)
            {
                await AuditSendAsync("reply", id, subject, envelopeRecips, Huherko.FakeSmtp.Server.Audit.AuditOutcome.Denied);
                return ExternalDeliveryDisabled(e.Message);
            }
            catch (Exception)
            {
                await AuditSendAsync("reply", id, subject, envelopeRecips, Huherko.FakeSmtp.Server.Audit.AuditOutcome.Failure);
                throw;
            }

            await AuditSendAsync("reply", id, subject, envelopeRecips, Huherko.FakeSmtp.Server.Audit.AuditOutcome.Success);
            return Ok();
        }

        /// <summary>
        /// Sends a message via the configured upstream/relay SMTP server.
        /// Accepts either text/html (for body only) or multipart/form-data (for body with optional attachments).
        /// </summary>
        /// <param name="to">List of email addresses separated by commas</param>
        /// <param name="cc">List of email addresses separated by commas</param>
        /// <param name="bcc">List of email addresses separated by commas</param>
        /// <param name="from">Email address</param>
        /// <param name="deliverToAll">True if the message should be delivered to the CC and BCC recipients in addition to the TO recipients. When false, the message is only delivered to the TO recipients, but the message headers will show the specified other recipients.</param>
        /// <param name="subject">The subject of message</param>
        /// <param name="bodyHtml">HTML body content (when using multipart/form-data)</param>
        /// <param name="attachments">Optional files to attach (when using multipart/form-data)</param>
        /// <param name="header">Optional custom headers in the form "Name: value" (repeat the query parameter for more). Headers that describe the sender, recipients or MIME structure (From, To, Subject, Content-*, Received, ...) cannot be set (ADR-049).</param>
        /// <returns></returns>
        [HttpPost("send")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.AdminOnlyPolicy)] // etap 4
        [Consumes("text/html", "multipart/form-data")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(void), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.BadRequest, typeof(ValidationProblemDetails), Description = "If a custom header is invalid or reserved.")]
        [SwaggerResponse(System.Net.HttpStatusCode.InternalServerError, typeof(void), Description = "If message fails to send.")]
        [SwaggerResponse(System.Net.HttpStatusCode.Conflict, typeof(ProblemDetails), Description = "If external relay and delivery are disabled or not configured.")]
        public async Task<IActionResult> Send(
            string to, 
            string cc, 
            string bcc, 
            string from, 
            bool deliverToAll, 
            string subject,
            [FromForm] string bodyHtml = null,
            [FromForm] List<IFormFile> attachments = null,
            [FromQuery(Name = "header")] string[] header = null)
        {
            // ADR-049: własne nagłówki sprawdzane przed wysyłką; zastrzeżone (From, To, Received, Content-*...) dają 400.
            IReadOnlyList<string> headerErrors = Huherko.FakeSmtp.Server.Sending.OutgoingHeaderPolicy.TryParse(header, out var customHeaders);
            if (headerErrors.Count > 0)
            {
                return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { ["header"] = headerErrors.ToArray() }));
            }

            // Handle different content types
            if (HttpContext.Request.ContentType?.StartsWith("text/html") == true)
            {
                bodyHtml = await HttpContext.Request.Body.ReadStringAsync(Encoding.UTF8);
            }

            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var customHeader in customHeaders)
            {
                headers[customHeader.Name] = customHeader.Value;
            }
      
            var toRecips = to?.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
            var ccRecips = cc?.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
            var bccRecips = bcc?.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

            List<string> envelopeRecips = deliverToAll ? [.. toRecips, .. ccRecips, .. bccRecips] : [.. toRecips];

            // Process attachments if provided
            if (FindTooLargeAttachment(attachments) is ActionResult tooLarge)
            {
                return tooLarge;
            }

            var attachmentInfos = await ProcessAttachments(attachments);

            try
            {
                this.server.Send(headers,
                    toRecips,
                    ccRecips,
                    from, envelopeRecips.Distinct().ToArray(), subject, bodyHtml, attachmentInfos);
            }
            catch (Huherko.FakeSmtp.Server.Relay.ExternalDeliveryDisabledException e)
            {
                await AuditSendAsync("compose", null, subject, envelopeRecips, Huherko.FakeSmtp.Server.Audit.AuditOutcome.Denied);
                return ExternalDeliveryDisabled(e.Message);
            }
            catch (Exception)
            {
                await AuditSendAsync("compose", null, subject, envelopeRecips, Huherko.FakeSmtp.Server.Audit.AuditOutcome.Failure);
                throw;
            }

            await AuditSendAsync("compose", null, subject, envelopeRecips, Huherko.FakeSmtp.Server.Audit.AuditOutcome.Success);
            return Ok();
        }

        /// <summary>Największy surowy EML przyjmowany przez <see cref="SendRaw"/> (jak domyślny MaxMessageSize).</summary>
        public const long MaxRawMessageBytes = 50L * 1024 * 1024;

        /// <summary>
        /// Sends a complete message (raw EML, message/rfc822) through the relay, without changing its content (ADR-049).
        /// The same relay rules apply as for Compose: every envelope recipient must be allowed by a FORWARD rule,
        /// and every sender from the envelope and the From/Sender headers is checked separately.
        /// </summary>
        /// <param name="from">Envelope sender (MAIL FROM). Defaults to the Sender header, then the first From address.</param>
        /// <param name="to">Envelope recipients (RCPT TO), separated by commas. Defaults to all To, Cc and Bcc addresses of the message.</param>
        [HttpPost("send/raw")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.AdminOnlyPolicy)]
        [Consumes("message/rfc822")]
        [RequestSizeLimit(MaxRawMessageBytes)]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(void), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.BadRequest, typeof(ProblemDetails), Description = "If the EML is invalid or has no sender or recipients.")]
        [SwaggerResponse(System.Net.HttpStatusCode.Conflict, typeof(ProblemDetails), Description = "If external relay is disabled or relay rules do not allow the message.")]
        public async Task<IActionResult> SendRaw(string from = null, string to = null)
        {
            MimeMessage message;
            try
            {
                using var buffer = new MemoryStream();
                await HttpContext.Request.Body.CopyToAsync(buffer);
                if (buffer.Length == 0)
                {
                    return Problem(detail: "EML content is empty.", statusCode: StatusCodes.Status400BadRequest, title: "Invalid message");
                }

                buffer.Position = 0;
                message = await MimeMessage.LoadAsync(buffer);
            }
            catch (Exception e) when (e is FormatException || e is ParseException)
            {
                return Problem(detail: "EML content could not be parsed: " + e.Message, statusCode: StatusCodes.Status400BadRequest, title: "Invalid message");
            }

            string envelopeFrom = !string.IsNullOrWhiteSpace(from)
                ? from.Trim()
                : message.Sender?.Address ?? message.From.Mailboxes.FirstOrDefault()?.Address;
            if (string.IsNullOrWhiteSpace(envelopeFrom) || !MailboxAddress.TryParse(envelopeFrom, out MailboxAddress parsedFrom))
            {
                return Problem(detail: "Envelope sender is missing or invalid (give 'from' or a From header).", statusCode: StatusCodes.Status400BadRequest, title: "Invalid sender");
            }

            envelopeFrom = parsedFrom.Address;
            string[] envelopeRecipients = !string.IsNullOrWhiteSpace(to)
                ? to.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes).Select(m => m.Address).ToArray();
            envelopeRecipients = envelopeRecipients.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (envelopeRecipients.Length == 0)
            {
                return Problem(detail: "No recipients (give 'to' or To/Cc/Bcc headers).", statusCode: StatusCodes.Status400BadRequest, title: "Invalid recipients");
            }

            string invalidRecipient = envelopeRecipients.FirstOrDefault(r => !MailboxAddress.TryParse(r, out _));
            if (invalidRecipient != null)
            {
                return Problem(detail: $"Invalid recipient address: {invalidRecipient}", statusCode: StatusCodes.Status400BadRequest, title: "Invalid recipients");
            }

            try
            {
                this.server.SendRaw(message, envelopeFrom, envelopeRecipients);
            }
            catch (Huherko.FakeSmtp.Server.Relay.ExternalDeliveryDisabledException e)
            {
                await AuditSendAsync("raw", null, message.Subject, envelopeRecipients, Huherko.FakeSmtp.Server.Audit.AuditOutcome.Denied);
                return ExternalDeliveryDisabled(e.Message);
            }
            catch (Exception)
            {
                await AuditSendAsync("raw", null, message.Subject, envelopeRecipients, Huherko.FakeSmtp.Server.Audit.AuditOutcome.Failure);
                throw;
            }

            await AuditSendAsync("raw", null, message.Subject, envelopeRecipients, Huherko.FakeSmtp.Server.Audit.AuditOutcome.Success);
            return Ok();
        }

        /// <summary>
        /// Marks a single message as read
        /// </summary>
        /// <param name="id">The ID of the message to mark read.</param>
        /// <returns></returns>
        [HttpPost("{id}/markRead")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.CanMarkMessagesReadPolicy)] // etap 4
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(void), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist")]
        public async Task<IActionResult> MarkMessageRead(Guid id)
        {
            if (!await messagesRepository.MarkMessageReadInScope(id, await GetAccessPrincipal()))
            {
                throw new FileNotFoundException($"Message with id {id} was not found.");
            }

            return Ok();
        }

        /// <summary>
        /// Oznacza jako przeczytane (albo nieprzeczytane) wyłącznie wskazane wiadomości. Każda wiadomość jest sprawdzana
        /// względem zakresu użytkownika po stronie serwera; wiadomości spoza zakresu trafiają do <c>notFound</c>
        /// i nie są zmieniane. Wymaga uprawnienia do oznaczania wiadomości.
        /// </summary>
        [HttpPost("bulk/markRead")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.CanMarkMessagesReadPolicy)]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BulkMarkReadResult), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.BadRequest, typeof(ProblemDetails), Description = "If no ids or more than 500 ids are given")]
        public async Task<ActionResult<BulkMarkReadResult>> BulkMarkRead([FromBody] BulkMarkReadRequest request)
        {
            if (ValidateBulkIds(request?.Ids) is ActionResult invalid)
            {
                return invalid;
            }

            AccessPrincipal principal = await GetAccessPrincipal();
            bool isRead = request.Read ?? true;
            var result = new BulkMarkReadResult();
            foreach (Guid id in request.Ids.Distinct())
            {
                if (await messagesRepository.SetMessageReadInScope(id, principal, isRead))
                {
                    result.Updated.Add(id);
                }
                else
                {
                    result.NotFound.Add(id);
                }
            }

            log.Information("Bulk mark {state}. Updated: {updated}, not found: {notFound}", isRead ? "read" : "unread", result.Updated.Count, result.NotFound.Count);
            return Ok(result);
        }

        /// <summary>
        /// ADR-058: przenosi wskazane wiadomości do folderu zalogowanego użytkownika. Dotyczy wyłącznie jego widoku:
        /// pozostali użytkownicy dalej widzą wiadomość tam, gdzie ją mieli. Wiadomości spoza zakresu trafiają do <c>notFound</c>.
        /// </summary>
        [HttpPost("bulk/move")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BulkMailResult), Description = "")]
        public Task<ActionResult<BulkMailResult>> BulkMove([FromBody] BulkMoveRequest request) => MoveOrCopy(request, copy: false);

        /// <summary>ADR-058: dodaje wiadomości do drugiego folderu użytkownika bez tworzenia fizycznej kopii.</summary>
        [HttpPost("bulk/copy")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BulkMailResult), Description = "")]
        public Task<ActionResult<BulkMailResult>> BulkCopy([FromBody] BulkMoveRequest request) => MoveOrCopy(request, copy: true);

        private async Task<ActionResult<BulkMailResult>> MoveOrCopy(BulkMoveRequest request, bool copy)
        {
            if (ValidateBulkIds(request?.Ids) is ActionResult invalid)
            {
                return invalid;
            }

            AccessPrincipal principal = await GetAccessPrincipal();
            if (userFolders == null || principal.UserId == null)
            {
                return BadRequest(new ProblemDetails { Title = "User folders are available only to signed-in users." });
            }

            var (outcome, result) = await userFolders.MoveAsync(principal, request.Ids, request.FolderId, copy, HttpContext.RequestAborted);
            if (outcome == Huherko.FakeSmtp.Server.Mail.MailFolderOutcome.NotFound)
            {
                return NotFound(new ProblemDetails { Title = "Folder does not exist." });
            }

            log.Information("Bulk {operation}. Updated: {updated}, not found: {notFound}", copy ? "copy" : "move", result.Updated.Count, result.NotFound.Count);
            return Ok(new BulkMailResult { Updated = result.Updated, NotFound = result.NotFound, Removed = result.Removed });
        }

        /// <summary>
        /// ADR-058: indywidualne usunięcie z własnej skrzynki. Pierwsze usunięcie przenosi wiadomość do Elementów usuniętych,
        /// drugie (z Elementów usuniętych) odbiera ją temu użytkownikowi. Fizyczny obiekt zostaje, a pozostali
        /// uprawnieni nadal ją widzą. Fizyczne usunięcie z serwera to osobna operacja z uprawnieniem DELETE_MESSAGE_FROM_SERVER.
        /// </summary>
        [HttpPost("bulk/trash")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BulkMailResult), Description = "")]
        public async Task<ActionResult<BulkMailResult>> BulkTrash([FromBody] BulkMessageRequest request)
        {
            if (ValidateBulkIds(request?.Ids) is ActionResult invalid)
            {
                return invalid;
            }

            AccessPrincipal principal = await GetAccessPrincipal();
            if (userFolders == null || principal.UserId == null)
            {
                return BadRequest(new ProblemDetails { Title = "User folders are available only to signed-in users." });
            }

            var result = await userFolders.TrashAsync(principal, request.Ids, HttpContext.RequestAborted);
            log.Information("Bulk trash. Moved: {updated}, removed from view: {removed}, not found: {notFound}", result.Updated.Count - result.Removed.Count, result.Removed.Count, result.NotFound.Count);
            return Ok(new BulkMailResult { Updated = result.Updated, NotFound = result.NotFound, Removed = result.Removed });
        }

        /// <summary>
        /// Marks all messages as read.
        /// </summary>
        /// <returns></returns>
        [HttpPost("markAllRead")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.CanMarkMessagesReadPolicy)] // etap 4
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(void), Description = "")]
        public async Task MarkAllRead(string mailboxName = MailboxOptions.DEFAULTNAME)
        {
            await messagesRepository.MarkAllMessagesReadInScope(mailboxName, await GetAccessPrincipal());
        }

        /// <summary>
        /// Downloads message in .eml (message/rfc822) format.
        /// </summary>
        /// <param name="id">The ID of the message to download</param>
        /// <returns></returns>
        [HttpGet("{id}/download")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(FileStreamResult), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]

        public async Task<FileStreamResult> DownloadMessage(Guid id)
        {
            Message result = await GetDbMessage(id, false);
            return new FileStreamResult(new MemoryStream(result.Data), "message/rfc822") { FileDownloadName = $"{id}.eml" };
        }
        /// <summary>
        /// Etap 10b (ADR-028): 409 z ProblemDetails, gdy zewnętrzny relay/dostarczanie jest wyłączone.
        /// </summary>
        /// <summary>Etap 14: wysłanie nowej wiadomości albo odpowiedzi przez relay (adresy odbiorców, bez treści).</summary>
        private Task AuditSendAsync(string kind, Guid? originalId, string subject, IEnumerable<string> recipients,
            Huherko.FakeSmtp.Server.Audit.AuditOutcome outcome) =>
            audit.RecordAsync(new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.MessageRelayed, outcome)
                .Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.Message, originalId, subject)
                .With("kind", kind)
                .With("recipients", recipients.Distinct().ToList()));

        private ObjectResult ExternalDeliveryDisabled(string detail)
        {
            // ADR-048: blokada przez reguły relay ma własny tytuł (relay jest włączony, ale reguły nie pozwalają).
            bool byRules = Huherko.FakeSmtp.Server.Relay.ExternalDeliveryDisabledException.IsRuleBlock(detail);
            return Problem(detail: detail, statusCode: StatusCodes.Status409Conflict,
                title: byRules ? "Blocked by relay rules" : "External relay and delivery are disabled");
        }

        /// <summary>
        /// Attempt to relay the specified message either to the original recipients or to those specified.
        /// </summary>
        /// <param name="id">The ID of the message to relay.</param>
        /// <param name="options"></param>
        /// <returns></returns>
        [HttpPost("{id}/relay")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.AdminOnlyPolicy)] // etap 4
        public async Task<IActionResult> RelayMessage(Guid id, [FromBody] MessageRelayOptions options)
        {
            var message = await GetDbMessage(id, true);
            string invalidAddress = options?.OverrideRecipientAddresses?.FirstOrDefault(a => !MailboxAddress.TryParse(a ?? "", out _));
            if (options?.OverrideRecipientAddresses?.Any(a => a == null) == true || invalidAddress != null)
            {
                return BadRequest(new ProblemDetails { Title = "Invalid recipient address", Detail = $"'{invalidAddress}' is not a valid e-mail address." });
            }

            RelayOutcome outcome = await RelayOneAsync(message, options?.OverrideRecipientAddresses);

            if (outcome.Status == BulkRelayStatus.Blocked)
            {
                return ExternalDeliveryDisabled(outcome.Detail);
            }

            if (outcome.Status == BulkRelayStatus.Failed)
            {
                return Problem("Failed to relay to recipients: " + outcome.Detail);
            }

            return Ok();
        }

        private sealed record RelayOutcome(string Status, string Detail);

        /// <summary>
        /// Relay jednej wiadomości z zakresu użytkownika: reguły relay (ADR-048), audyt i zapis historii relay.
        /// Wspólne dla pojedynczego relay i relay hurtowego (ADR-049).
        /// </summary>
        private async Task<RelayOutcome> RelayOneAsync(Message message, string[] overrideRecipientAddresses)
        {
            var relayResult = server.TryRelayMessage(message,
                overrideRecipientAddresses?.Length > 0
                    ? overrideRecipientAddresses.Select(a => MailboxAddress.Parse(a)).ToArray()
                    : null,
                Huherko.FakeSmtp.Server.Relay.RelayMode.Manual);

            // Etap 10b (ADR-028): bez zgody administratora relay nie jest próbowany; jasny błąd zamiast cichego 200.
            await audit.RecordAsync(new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.MessageRelayed,
                    relayResult.WasBlocked ? Huherko.FakeSmtp.Server.Audit.AuditOutcome.Denied
                    : relayResult.Exceptions.Any() ? Huherko.FakeSmtp.Server.Audit.AuditOutcome.Failure
                    : Huherko.FakeSmtp.Server.Audit.AuditOutcome.Success)
                .Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.Message, message.Id, message.Subject)
                .With("kind", "relay")
                .With("recipients", relayResult.RelayRecipients?.Select(r => r.Email).ToList())
                .With("failedRecipients", relayResult.Exceptions.Select(e => e.Key.Address).ToList()));

            if (relayResult.WasBlocked)
            {
                return new RelayOutcome(BulkRelayStatus.Blocked, relayResult.BlockedReason);
            }

            if (relayResult.Exceptions.Any())
            {
                return new RelayOutcome(BulkRelayStatus.Failed,
                    string.Join(". ", relayResult.Exceptions.Select(e => e.Key.Address + ": " + e.Value.Message)));
            }

            if (relayResult.WasRelayed)
            {
                foreach (var relay in relayResult.RelayRecipients)
                {
                    message.AddRelay(new MessageRelay { SendDate = relay.RelayDate, To = relay.Email });
                }

                messagesRepository.DbContext.SaveChanges();
            }

            return new RelayOutcome(BulkRelayStatus.Relayed, null);
        }

        /// <summary>
        /// Usuwa wiele zaznaczonych wiadomości (ADR-049). Wymaga tego samego uprawnienia co usuwanie jednej
        /// wiadomości (nadaje je administrator). Wiadomości spoza zakresu użytkownika trafiają do <c>notFound</c>.
        /// </summary>
        [HttpPost("bulk/delete")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.CanDeleteMessagesPolicy)]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BulkDeleteResult), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.BadRequest, typeof(ProblemDetails), Description = "If no ids or more than 500 ids are given")]
        public async Task<ActionResult<BulkDeleteResult>> BulkDelete([FromBody] BulkMessageRequest request)
        {
            if (ValidateBulkIds(request?.Ids) is ActionResult invalid)
            {
                return invalid;
            }

            AccessPrincipal principal = await GetAccessPrincipal();
            var result = new BulkDeleteResult();
            foreach (Guid id in request.Ids.Distinct())
            {
                var info = await Huherko.FakeSmtp.Server.Audit.MessageAudit.DescribeAsync(messagesRepository.GetMessagesInScope(principal), id);
                if (await messagesRepository.DeleteMessageInScope(id, principal))
                {
                    result.Deleted.Add(id);
                    await audit.RecordAsync(Huherko.FakeSmtp.Server.Audit.MessageAudit.Deleted(id, info).With("bulk", true));
                }
                else
                {
                    result.NotFound.Add(id);
                }
            }

            log.Information("Bulk delete. Deleted: {deleted}, not found: {notFound}", result.Deleted.Count, result.NotFound.Count);
            return Ok(result);
        }

        /// <summary>
        /// Przekazuje (relay) wiele zaznaczonych wiadomości (ADR-049). Tylko administrator; każda wiadomość przechodzi
        /// przez reguły relay administratora (ADR-048) tak samo jak przy relay pojedynczej wiadomości.
        /// Zwraca wynik dla każdej wiadomości (częściowy sukces jest możliwy).
        /// </summary>
        [HttpPost("bulk/relay")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.AdminOnlyPolicy)]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(BulkRelayResult), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.BadRequest, typeof(ProblemDetails), Description = "If no ids or more than 500 ids are given, or a recipient address is invalid")]
        public async Task<ActionResult<BulkRelayResult>> BulkRelay([FromBody] BulkRelayRequest request)
        {
            if (ValidateBulkIds(request?.Ids) is ActionResult invalid)
            {
                return invalid;
            }

            string[] overrides = request.OverrideRecipientAddresses?
                .Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).ToArray() ?? [];
            foreach (string address in overrides)
            {
                if (!MailboxAddress.TryParse(address, out _))
                {
                    return Problem(detail: $"Invalid recipient address: {address}", statusCode: StatusCodes.Status400BadRequest, title: "Invalid recipient");
                }
            }

            AccessPrincipal principal = await GetAccessPrincipal();
            var result = new BulkRelayResult();
            foreach (Guid id in request.Ids.Distinct())
            {
                Message message = await messagesRepository.TryGetMessageInScope(id, principal, true);
                if (message == null)
                {
                    result.Results.Add(new BulkRelayItemResult { Id = id, Status = BulkRelayStatus.NotFound });
                    continue;
                }

                RelayOutcome outcome = await RelayOneAsync(message, overrides);
                result.Results.Add(new BulkRelayItemResult { Id = id, Status = outcome.Status, Detail = outcome.Detail });
            }

            return Ok(result);
        }

        private ActionResult ValidateBulkIds(Guid[] ids)
        {
            if (ids == null || ids.Length == 0)
            {
                return Problem(detail: "At least one message id is required.", statusCode: StatusCodes.Status400BadRequest, title: "No messages selected");
            }

            if (ids.Length > BulkMessageRequest.MaxIds)
            {
                return Problem(detail: $"At most {BulkMessageRequest.MaxIds} messages can be processed in one request.",
                    statusCode: StatusCodes.Status400BadRequest, title: "Too many messages");
            }

            return null;
        }

        /// <summary>
        /// Returns the MIME part contents for the specified message and part.
        /// </summary>
        /// <param name="id">Message ID</param>
        /// <param name="partid">Part ID</param>
        /// <param name="download">True to return the part as a file download (Content-Disposition: attachment).</param>
        /// <returns></returns>
        [HttpGet("{id}/part/{partid}/content")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(string), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message or part does not exist")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<FileStreamResult> GetPartContent(Guid id, string partid, bool download=false)
        {
            var result = ApiModel.Message.GetPartContent(await GetMessage(id), partid, download);

            // Etap 10c (ADR-011, ADR-029): podgląd inline tylko dla bezpiecznych typów, reszta jako załącznik;
            // nosniff zawsze, CSP z sandbox dla wszystkiego poza PDF.
            var response = HttpContext?.Response;
            Huherko.FakeSmtp.Server.Html.ContentSecurityHeaders.ApplyNoSniff(response);
            if (Huherko.FakeSmtp.Server.Html.ContentSecurityHeaders.NeedsContentPolicy(result.ContentType))
            {
                Huherko.FakeSmtp.Server.Html.ContentSecurityHeaders.ApplyUntrustedContentPolicy(response);
            }

            return result;
        }

        /// <summary>
        /// Lists the attachments of a message (flat list with name, type, size and download URL). The message must be in the
        /// caller's scope; otherwise the answer is 404 like for a message that does not exist.
        /// </summary>
        /// <param name="id">Message ID</param>
        [HttpGet("{id}/attachments")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(MessageAttachment[]), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist or is not available to you")]
        public async Task<MessageAttachment[]> GetAttachments(Guid id)
        {
            ApiModel.Message message = await GetMessage(id);
            return message.Parts.Flatten(p => p.ChildParts)
                .Where(p => p.IsAttachment)
                .Select(p => new MessageAttachment
                {
                    PartId = p.Id,
                    FileName = PunyCodeReplacer.DecodePunycode(!string.IsNullOrEmpty(p.MimeEntity?.ContentDisposition?.FileName)
                        ? p.MimeEntity.ContentDisposition.FileName
                        : p.MimeEntity?.ContentType?.Name),
                    ContentType = p.MimeEntity?.ContentType?.MimeType,
                    ContentId = p.ContentId,
                    IsInline = p.MimeEntity?.ContentDisposition?.Disposition == "inline",
                    Size = p.Size,
                    Url = $"api/messages/{id}/part/{p.Id}/content?download=true",
                }).ToArray();
        }

        /// <summary>
        /// Returns the source text of MIME part contents for the specified message and part.
        /// </summary>
        /// <param name="id">Message ID</param>
        /// <param name="partid">Part ID</param>
        /// <returns></returns>
        [HttpGet("{id}/part/{partid}/source")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(string), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message or part does not exist")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<string> GetPartSource(Guid id, string partid)
        {
            return ApiModel.Message.GetPartContentAsText(await GetMessage(id), partid);
        }

        /// <summary>
        /// Returns the raw source of MIME part contents for the specified message and part.
        /// </summary>
        /// RAW source is before any content decoding steps like base64.
        /// <param name="id">Message ID</param>
        /// <param name="partid">Part ID</param>
        /// <returns></returns>
        [HttpGet("{id}/part/{partid}/raw")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(string), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message or part does not exist")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<string> GetPartSourceRaw(Guid id, string partid)
        {
            return ApiModel.Message.GetPartSource(await GetMessage(id), partid);
        }

        /// <summary>
        /// Returns the raw source text of the specified message.
        /// </summary>
        /// RAW source is before any content decoding steps like base64.
        /// <param name="id">Message ID</param>
        /// <returns></returns>
        [HttpGet("{id}/raw")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(string), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist")]
        public async Task<string> GetMessageSourceRaw(Guid id)
        {
            ApiModel.Message message = await GetMessage(id);
            return ApiModel.Message.DecodeSourceText(message, message.Data, message.MimeMessage?.Body?.ContentType.CharsetEncoding);
        }

        /// <summary>
        /// Returns the source text of the specified message.
        /// </summary>
        /// <param name="id">Message ID</param>
        /// <returns></returns>
        [HttpGet("{id}/source")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(string), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<string> GetMessageSource(Guid id)
        {
            ApiModel.Message message = await GetMessage(id);

            return message.MimeMessage?.HtmlBody ?? message.MimeMessage?.TextBody ?? "";
        }

        /// <summary>
        /// Returns the plain text body of the specified message if one exists.
        /// </summary>
        /// <param name="id">The ID of the message to get body of.</param>
        /// <returns></returns>
        [HttpGet("{id}/plaintext")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(string), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message or part does not exist")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<ActionResult<string>> GetMessagePlainText(Guid id)
        {
            ApiModel.Message message = await GetMessage(id);

            if (message.MimeMessage == null)
            {
                return Content(ApiModel.Message.DecodeSourceText(message, message.Data, null));
            }

            string plaintext = message.MimeMessage?.TextBody;
            if (plaintext == null)
            {
                return NotFound("MIME message does not have a plain text body");
            }

            return plaintext;
        }

        /// <summary>
        /// Returns the HTML text body of the specified message if one exists.
        /// </summary>
        /// <param name="id">The ID of the message to get body of.</param>
        /// <param name="sanitize">Sanitize the HTML (default). Only administrators may pass false to get the raw HTML.</param>
        /// <returns></returns>

        [HttpGet("{id}/html")]
        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]

        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(string), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message or part does not exist")]
        [SwaggerResponse(System.Net.HttpStatusCode.Forbidden, typeof(void), Description = "If sanitize=false is requested by a user who is not an administrator")]
        public async Task<ActionResult<string>> GetMessageHtml(Guid id, bool? sanitize = null)
        {
            // Etap 10c (ADR-011, ADR-029): HTML jest zawsze sanitizowany po stronie serwera. Wyłączyć to może tylko
            // Administrator: jawnie (sanitize=false) albo ustawieniem DisableMessageSanitisation, które dla
            // pozostałych użytkowników nie działa.
            var principal = await GetAccessPrincipal();
            bool isAdministrator = principal.IsAdministrator;
            if (sanitize == false && !isAdministrator)
            {
                return StatusCode(StatusCodes.Status403Forbidden, "Only administrators can disable HTML sanitisation.");
            }

            bool applySanitisation = sanitize ?? !(isAdministrator && (serverOptions?.CurrentValue.DisableMessageSanitisation ?? false));

            ApiModel.Message message = await GetMessage(id);

            string html = message.MimeMessage?.HtmlBody;

            if (html == null)
            {
                return NotFound("Message does not have a HTML body");
            }

            // Obrazy cid: są osadzane jako data: (do limitu), bo ramka z sandbox ma nieprzezroczyste pochodzenie
            // i przeglądarka nie wysyła z niej ciasteczka sesji (SameSite=Strict), więc adres API by nie zadziałał.
            // Większe obrazy dostają adres części (działa przy otwarciu bezpośrednio i w trybie bez sanitizacji).
            var allParts = message.Parts.Flatten(p => p.ChildParts).ToList();
            var resolvedCids = new Dictionary<string, string>(StringComparer.Ordinal);
            long embeddedBytes = 0;
            string ResolveCid(string cid)
            {
                if (resolvedCids.TryGetValue(cid, out var known))
                {
                    return known;
                }

                var part = allParts.FirstOrDefault(p => p.ContentId == cid);
                string resolved = $"api/Messages/{id}/part/{part?.Id ?? "notfound"}/content";
                if (part?.MimeEntity is MimePart mimePart && mimePart.Content != null
                    && Huherko.FakeSmtp.Server.Html.MessageHtmlSanitizer.IsEmbeddableImageType(mimePart.ContentType?.MimeType))
                {
                    using var data = new MemoryStream();
                    mimePart.Content.DecodeTo(data);
                    if (data.Length <= MaxEmbeddedCidImageBytes && embeddedBytes + data.Length <= MaxEmbeddedCidImagesTotalBytes)
                    {
                        embeddedBytes += data.Length;
                        resolved = $"data:{mimePart.ContentType.MimeType.ToLowerInvariant()};base64,{Convert.ToBase64String(data.GetBuffer(), 0, (int)data.Length)}";
                    }
                }

                resolvedCids[cid] = resolved;
                return resolved;
            }

            string result;
            bool modified = false;
            if (applySanitisation)
            {
                var sanitised = Huherko.FakeSmtp.Server.Html.MessageHtmlSanitizer.Sanitize(html, ResolveCid);
                result = sanitised.Html;
                modified = sanitised.Modified;
            }
            else
            {
                result = Huherko.FakeSmtp.Server.Html.MessageHtmlSanitizer.RewriteCidImagesOnly(html, ResolveCid);
            }

            var response = HttpContext?.Response;
            Huherko.FakeSmtp.Server.Html.ContentSecurityHeaders.ApplyUntrustedContentPolicy(response);
            if (response != null)
            {
                response.Headers[Huherko.FakeSmtp.Server.Html.ContentSecurityHeaders.SanitizedHeader] = applySanitisation ? "true" : "false";
                response.Headers[Huherko.FakeSmtp.Server.Html.ContentSecurityHeaders.ModifiedHeader] = modified ? "true" : "false";
                // Wynik zależy od roli i ustawienia, nie tylko od adresu, a treść wiadomości nie może trafić do żadnego cache (ADR-084).
                response.Headers["Cache-Control"] = "no-store";
            }

            return result;
        }

        /// <summary>
        /// Deletes the specified message.
        /// </summary>
        /// <param name="id">Message ID</param>
        /// <returns></returns>
        [HttpDelete("{id}")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.CanDeleteMessagesPolicy)] // etap 4
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(void), Description = "")]
        [SwaggerResponse(System.Net.HttpStatusCode.NotFound, typeof(void), Description = "If the message does not exist")]
        public async Task<IActionResult> Delete(Guid id)
        {
            log.Information("Deleting message. MessageId: {messageId}", id);
            AccessPrincipal principal = await GetAccessPrincipal();
            var info = await Huherko.FakeSmtp.Server.Audit.MessageAudit.DescribeAsync(messagesRepository.GetMessagesInScope(principal), id);
            if (!await messagesRepository.DeleteMessageInScope(id, principal))
            {
                throw new FileNotFoundException($"Message with id {id} was not found.");
            }

            await audit.RecordAsync(Huherko.FakeSmtp.Server.Audit.MessageAudit.Deleted(id, info));
            return Ok();
        }

        /// <summary>
        /// Imports a single message file (EML, or Outlook MSG detected by its signature) as a new message.
        /// </summary>
        /// <param name="mailboxName">Mailbox name to import the message into. The mailbox must exist.</param>
        /// <param name="folderName">Folder to import into (e.g. "Sent"). Defaults to INBOX. The folder must exist in the mailbox (ADR-049).</param>
        /// <returns>The ID of the imported message</returns>
        [HttpPut]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.AdminOnlyPolicy)] // etap 4
        [Consumes("message/rfc822", "application/vnd.ms-outlook", "application/octet-stream")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(Guid), Description = "ID of the imported message")]
        [SwaggerResponse(System.Net.HttpStatusCode.BadRequest, typeof(void), Description = "If the EML content is invalid, or the mailbox or folder does not exist")]
        public async Task<ActionResult<Guid>> ImportMessage(string mailboxName = MailboxOptions.DEFAULTNAME, string folderName = MailboxFolder.INBOX)
        {
            // ADR-049 (pomysł z upstream PR #2104): import do wybranego folderu. Skrzynka i folder muszą istnieć;
            // dawniej brakująca skrzynka była tworzona bez folderów, a wiadomość zostawała bez folderu (niewidoczna).
            var dbContext = messagesRepository.DbContext;
            if (string.IsNullOrWhiteSpace(folderName))
            {
                folderName = MailboxFolder.INBOX;
            }

            var mailbox = await dbContext.Mailboxes.FirstOrDefaultAsync(m => m.Name == mailboxName);
            if (mailbox == null)
            {
                return BadRequest($"Mailbox '{mailboxName}' does not exist");
            }

            // INBOX bez rozróżniania wielkości liter (RFC 3501), pozostałe foldery dokładnie po nazwie.
            bool isInbox = string.Equals(folderName, MailboxFolder.INBOX, StringComparison.OrdinalIgnoreCase);
            var folder = isInbox
                ? await dbContext.MailboxFolders.FirstOrDefaultAsync(f => f.MailboxId == mailbox.Id && f.Name == MailboxFolder.INBOX)
                : await dbContext.MailboxFolders.FirstOrDefaultAsync(f => f.MailboxId == mailbox.Id && f.Name == folderName);
            if (folder == null)
            {
                return BadRequest($"Folder '{folderName}' does not exist in mailbox '{mailboxName}'");
            }

            try
            {
                // Read EML content from request body
                byte[] emlData;
                using (var stream = new MemoryStream())
                {
                    await HttpContext.Request.Body.CopyToAsync(stream);
                    emlData = stream.ToArray();
                }

                if (emlData.Length == 0)
                {
                    return BadRequest("EML content is empty");
                }

                // ADR-086: ten sam import przyjmuje każdy obsługiwany format; Outlook .msg rozpoznajemy po sygnaturze pliku.
                MimeMessage mimeMessage;
                if (Huherko.FakeSmtp.Server.Transfer.MsgConverter.IsMsg(emlData))
                {
                    mimeMessage = Huherko.FakeSmtp.Server.Transfer.MsgConverter.ToMime(emlData);
                    using var converted = new MemoryStream();
                    mimeMessage.WriteTo(converted);
                    emlData = converted.ToArray();
                }
                else
                {
                    using var emlStream = new MemoryStream(emlData);
                    mimeMessage = await MimeMessage.LoadAsync(emlStream);
                }
                
                // Create ImportedMessage instance
                var importedMessage = new ImportedMessage(emlData);

                // Extract recipients from the EML file
                var recipients = new List<string>();
                if (mimeMessage.To?.Any() == true)
                {
                    recipients.AddRange(mimeMessage.To.OfType<MailboxAddress>().Select(a => a.Address));
                }
                if (mimeMessage.Cc?.Any() == true)
                {
                    recipients.AddRange(mimeMessage.Cc.OfType<MailboxAddress>().Select(a => a.Address));
                }
                if (mimeMessage.Bcc?.Any() == true)
                {
                    recipients.AddRange(mimeMessage.Bcc.OfType<MailboxAddress>().Select(a => a.Address));
                }

                // If no recipients found, use a default one
                if (!recipients.Any())
                {
                    recipients.Add("imported@localhost");
                }

                // Set up the ImportedMessage properties
                foreach (var recipient in recipients)
                {
                    importedMessage.AddRecipient(recipient);
                }
                importedMessage.From = mimeMessage.From?.OfType<MailboxAddress>().FirstOrDefault()?.Address ?? "imported@localhost";

                // Convert using existing MessageConverter
                var messageConverter = new MessageConverter(mimeProcessingService);
                var dbMessage = await messageConverter.ConvertAsync(importedMessage, recipients.ToArray(), DbModel.MessageAclDataSource.Imported);

                dbMessage.Mailbox = mailbox;
                dbMessage.MailboxFolder = folder;
                // Wiadomość zaimportowana do Sent to własna wysłana poczta: od razu przeczytana.
                dbMessage.IsUnread = folder.Name != MailboxFolder.SENT;

                dbMessage.ImapUid = ImapUidAllocator.AllocateNextUid(dbContext);

                // Add to database
                dbContext.Messages.Add(dbMessage);
                await dbContext.SaveChangesAsync();

                await audit.RecordAsync(new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.MessageImported)
                    .Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.Message, dbMessage.Id, dbMessage.Subject)
                    .With("mailbox", mailbox.Name)
                    .With("folder", folder.Name));

                return Ok(dbMessage.Id);
            }
            catch (Exception ex)
            {
                log.Error(ex, "Failed to import EML file. ExceptionType: {exceptionType}", ex.GetType().Name);
                return BadRequest($"Failed to import EML: {ex.Message}");
            }
        }


        /// <summary>
        /// Deletes all messages.
        /// </summary>
        /// <returns></returns>
        [HttpDelete("*")]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.CanDeleteMessagesPolicy)] // etap 4
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(void), Description = "")]
        public async Task DeleteAll(string mailboxName = MailboxOptions.DEFAULTNAME)
        {
            log.Information("Deleting all messages. Mailbox: {mailboxName}", mailboxName);
            AccessPrincipal principal = await GetAccessPrincipal();
            // S11-030: the number of messages that were really deleted; a count made before differed when mail arrived in between.
            int count = await messagesRepository.DeleteAllMessagesInScope(mailboxName, principal);
            await audit.RecordAsync(new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.MailboxMessagesDeleted)
                .Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.Mailbox, mailboxName, mailboxName)
                .With("messageCount", count)
                .With("scope", principal.IsAdministrator ? "all" : "acl"));
        }

        /// <summary>
        /// Returns available folders for the specified mailbox.
        /// </summary>
        /// <param name="mailboxName">Mailbox name. If not specified, defaults to the mailboxName with name 'Default'</param>
        /// <returns></returns>
        [HttpGet("folders")]
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(string[]), Description = "")]
        public async Task<string[]> GetFolders(string mailboxName = MailboxOptions.DEFAULTNAME)
        {
            AccessPrincipal principal = await GetAccessPrincipal();
            if (userFolders != null && principal.UserId != null)
            {
                return (await userFolders.ListAsync(principal.UserId.Value, HttpContext.RequestAborted)).Select(f => f.Path).ToArray();
            }

            return messagesRepository.GetFolderNamesInScope(mailboxName, principal)
                .OrderBy(f => f == MailboxFolder.INBOX ? 0 : f == MailboxFolder.SENT ? 1 : 2).ThenBy(f => f)
                .ToArray();
        }
    }
}