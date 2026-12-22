using System;
using Microsoft.Extensions.DependencyInjection;

namespace Huherko.FakeSmtp.Server.Imap
{
    internal static class ImapScopes
    {
        /// <summary>
        /// S11-029: opens a scope for an object that will own it. When creating that object fails (for example the account lookup on a
        /// locked database), nobody else can close the scope, so its database connection stayed open.
        /// </summary>
        public static T Open<T>(IServiceScopeFactory factory, Func<IServiceScope, T> create)
        {
            IServiceScope scope = factory.CreateScope();
            try
            {
                return create(scope);
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }
    }
}
