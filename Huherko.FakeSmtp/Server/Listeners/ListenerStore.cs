using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Listeners
{
    /// <summary>Trwały zapis listenerów (wydzielony, żeby testy mogły zasymulować błąd zapisu i rollback).</summary>
    public interface IListenerStore
    {
        Task<List<Listener>> ListAsync();

        Task AddAsync(Listener listener);

        Task UpdateAsync(Listener listener);

        Task DeleteAsync(Guid id);
    }

    public sealed class EfListenerStore : IListenerStore
    {
        private readonly IServiceScopeFactory scopes;

        public EfListenerStore(IServiceScopeFactory scopes)
        {
            this.scopes = scopes;
        }

        public async Task<List<Listener>> ListAsync()
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
            return await db.Listeners.AsNoTracking().OrderBy(l => l.CreatedAt).ToListAsync();
        }

        public async Task AddAsync(Listener listener)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
            db.Listeners.Add(listener);
            await db.SaveChangesAsync();
        }

        public async Task UpdateAsync(Listener listener)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
            db.Listeners.Update(listener);
            await db.SaveChangesAsync();
        }

        public async Task DeleteAsync(Guid id)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
            await db.Listeners.Where(l => l.Id == id).ExecuteDeleteAsync();
        }
    }
}
