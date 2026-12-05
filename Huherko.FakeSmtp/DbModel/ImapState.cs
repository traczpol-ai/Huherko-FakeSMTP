using System;
using System.ComponentModel.DataAnnotations;

namespace Huherko.FakeSmtp.DbModel
{
    public class ImapState
    {
        [Key]
        public Guid Id { get; set; }

        public long LastUid { get; set; }
    }
}
