using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Server.Acl;

namespace Rnwood.Smtp4dev.Controllers
{
    /// <summary>
    /// Returns information about the version of smtp4dev
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [UseEtagFilter]
    public class MailboxesController : Controller
    {
        private readonly IMessagesRepository messagesRepository;
        private readonly IMessageAccessService accessService;

        public MailboxesController(IMessagesRepository messagesRepository, IMessageAccessService accessService)
        {
            this.messagesRepository = messagesRepository;
            this.accessService = accessService;
        }

        /// <summary>
        /// Gets list of mailboxes.
        /// Etap 6 (ADR-023): administrator dostaje wszystkie mailboxy, User tylko te, w których ma co najmniej
        /// jedną wiadomość w swoim zakresie ACL (nazwy innych mailboxów nie są ujawniane).
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        public async Task<ActionResult<IList<Mailbox>>> GetAll()
        {
            AccessPrincipal principal = await accessService.GetPrincipalAsync(User);
            return messagesRepository.GetMailboxesInScope(principal).ToList();
        }
    }
}
