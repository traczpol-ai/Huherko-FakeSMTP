using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rnwood.Smtp4dev.Data;
using Rnwood.Smtp4dev.DbModel;

namespace Rnwood.Smtp4dev.Server.Listeners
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
            var db = scope.ServiceProvider.GetRequiredService<Smtp4devDbContext>();
            return await db.Listeners.AsNoTracking().OrderBy(l => l.CreatedAt).ToListAsync();
        }

        public async Task AddAsync(Listener listener)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Smtp4devDbContext>();
            db.Listeners.Add(listener);
            await db.SaveChangesAsync();
        }

        public async Task UpdateAsync(Listener listener)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Smtp4devDbContext>();
            db.Listeners.Update(listener);
            await db.SaveChangesAsync();
        }

        public async Task DeleteAsync(Guid id)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Smtp4devDbContext>();
            await db.Listeners.Where(l => l.Id == id).ExecuteDeleteAsync();
        }
    }
}
