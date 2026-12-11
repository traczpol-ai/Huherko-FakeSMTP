using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>
    /// ADR-064: efektywne uprawnienia eksportu użytkownika. Zasada jak w ADR-053: uprawnienia konta i włączonych grup się
    /// sumują (OR). Rola Administrator ma wszystkie formaty, ale NIE ma automatycznie prawa do eksportu cudzych skrzynek:
    /// EXPORT_OTHER_USERS musi być nadane jawnie na koncie albo w grupie.
    /// </summary>
    public static class ExportPermissions
    {
        /// <summary>Efektywne flagi; nieznany albo wyłączony użytkownik nie ma żadnych.</summary>
        public static async Task<ExportFormats> LoadAsync(FakeSmtpDbContext dbContext, Guid userId, CancellationToken cancellationToken = default)
        {
            var user = await dbContext.AppUsers.AsNoTracking().Where(u => u.Id == userId)
                .Select(u => new { u.IsEnabled, u.RoleId, u.ExportFormats }).SingleOrDefaultAsync(cancellationToken);
            if (user == null || !user.IsEnabled)
            {
                return ExportFormats.None;
            }

            int groupBits = 0;
            var groups = await dbContext.UserGroupMembers.AsNoTracking()
                .Where(m => m.UserId == userId && m.Group.IsEnabled).Select(m => m.Group.ExportFormats).ToListAsync(cancellationToken);
            foreach (int bits in groups)
            {
                groupBits |= bits;
            }

            var flags = (ExportFormats)(user.ExportFormats | groupBits);
            if (user.RoleId == Role.AdministratorId)
            {
                flags |= ExportFormatNames.AllFormats;
            }

            return flags;
        }

        public static bool Allows(ExportFormats effective, ExportFormats required) => required != ExportFormats.None && (effective & required) == required;
    }
}
