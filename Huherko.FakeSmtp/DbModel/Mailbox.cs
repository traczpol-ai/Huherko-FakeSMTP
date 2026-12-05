using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Rnwood.SmtpServer;

namespace Huherko.FakeSmtp.DbModel
{
    public class Mailbox
    {
        public Mailbox()
        {

        }

        [Key]
        public Guid Id { get; set; }

        public string Name { get; set; }

        public List<MailboxFolder> MailboxFolders { get; set; } = new List<MailboxFolder>();
    }
}
