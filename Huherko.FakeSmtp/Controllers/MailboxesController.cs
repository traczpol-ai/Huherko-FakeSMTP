using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// Returns information about the version of Huherko FakeSMTP
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [UseEtagFilter]
    [Authorize]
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
        /// Gets list of mailboxes. An administrator gets all mailboxes, a User only those with at least one message
        /// inside the own access rules (the names of the others are not revealed).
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
