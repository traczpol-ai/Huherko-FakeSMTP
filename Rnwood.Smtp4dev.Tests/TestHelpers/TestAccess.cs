using System;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Server.Acl;

namespace Rnwood.Smtp4dev.Tests.TestHelpers
{
    /// <summary>
    /// Stała tożsamość dla testów kontrolerów sprzed etapu 6, które nie sprawdzają ACL: zawsze Administrator.
    /// Testy zakresu używają prawdziwego <see cref="MessageAccessService"/> (Controllers/MessageAccessControllerTests).
    /// </summary>
    internal sealed class TestAccess : IMessageAccessService
    {
        public static TestAccess Administrator { get; } = new TestAccess(AccessPrincipal.Administrator(Guid.NewGuid()));

        private readonly AccessPrincipal principal;

        private TestAccess(AccessPrincipal principal) => this.principal = principal;

        public Task<AccessPrincipal> GetPrincipalAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(principal);

        public Task<AccessPrincipal> GetPrincipalAsync(ClaimsPrincipal user, CancellationToken cancellationToken = default) => Task.FromResult(principal);

        public Expression<Func<Message, bool>> GetScopePredicate(AccessPrincipal p) => m => p != null && p.IsAdministrator;

        public IQueryable<Message> ApplyScope(IQueryable<Message> query, AccessPrincipal p) => p?.IsAdministrator == true ? query : query.Where(m => false);

        public Task<Message> GetAuthorizedMessageAsync(Guid id, AccessPrincipal p, bool tracked = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
