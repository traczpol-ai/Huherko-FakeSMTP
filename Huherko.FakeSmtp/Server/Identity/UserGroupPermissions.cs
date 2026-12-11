using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Microsoft.EntityFrameworkCore;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// ADR-053: uprawnienia nadawane użytkownikowi przez jego grupy. Reguła rozstrzygania: uprawnienia bezpośrednie i
    /// grupowe się sumują (OR), a jedynym sposobem odebrania uprawnienia jest wyłączenie go wszędzie, gdzie jest nadane
    /// (na koncie i w każdej włączonej grupie użytkownika). Wyłączona grupa nie nadaje niczego. Rola Administrator
    /// ma wszystko niezależnie od grup.
    /// </summary>
    public static class UserGroupPermissions
    {
        public static async Task<GroupGrants> LoadAsync(FakeSmtpDbContext dbContext, Guid userId, CancellationToken cancellationToken = default)
        {
            var rows = await dbContext.UserGroupMembers.AsNoTracking()
                .Where(m => m.UserId == userId && m.Group.IsEnabled)
                .Select(m => new { m.Group.CanMarkMessagesRead, m.Group.CanDeleteMessages, m.Group.CanViewAllRecipients })
                .ToListAsync(cancellationToken);

            return new GroupGrants(
                rows.Any(r => r.CanMarkMessagesRead),
                rows.Any(r => r.CanDeleteMessages),
                rows.Any(r => r.CanViewAllRecipients));
        }

        /// <summary>Wczytuje uprawnienia grupowe do (nieśledzonego) użytkownika i zwraca go.</summary>
        public static async Task<AppUser> ApplyAsync(FakeSmtpDbContext dbContext, AppUser user, CancellationToken cancellationToken = default)
        {
            if (user != null)
            {
                user.GroupGrants = await LoadAsync(dbContext, user.Id, cancellationToken);
            }

            return user;
        }
    }
}
