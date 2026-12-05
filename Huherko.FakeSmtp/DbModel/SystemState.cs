using System;
using System.ComponentModel.DataAnnotations;

namespace Huherko.FakeSmtp.DbModel
{
    /// <summary>
    /// Stan systemu w bazie, jeden wiersz o stałym <see cref="SingletonId"/> (ADR-004).
    /// <see cref="BootstrapCompleted"/> zamyka bootstrap administratora na stałe,
    /// także gdy administrator zostanie później usunięty.
    /// </summary>
    public class SystemState
    {
        public const int SingletonId = 1;

        [Key]
        public int Id { get; set; } = SingletonId;

        public bool BootstrapCompleted { get; set; }

        public DateTime? BootstrapCompletedAt { get; set; }

        /// <summary>Kanał, którym utworzono pierwszego administratora: "cli" albo "web".</summary>
        [MaxLength(16)]
        public string BootstrapCompletedVia { get; set; }
    }
}
