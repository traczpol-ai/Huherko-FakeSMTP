using System;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Tests.TestHelpers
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

        public Task<System.Collections.Generic.IReadOnlyList<AdminOnlyMessage>> GetAdminOnlyMessagesAsync(AccessPrincipal p, System.Collections.Generic.IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
            Task.FromResult<System.Collections.Generic.IReadOnlyList<AdminOnlyMessage>>(Array.Empty<AdminOnlyMessage>());

        public Task<System.Collections.Generic.IReadOnlyList<ReadAuditMessage>> GetReadAuditInfoAsync(AccessPrincipal p, System.Collections.Generic.IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
            Task.FromResult<System.Collections.Generic.IReadOnlyList<ReadAuditMessage>>(Array.Empty<ReadAuditMessage>());

        public Task<Message> GetAuthorizedMessageAsync(Guid id, AccessPrincipal p, bool tracked = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
