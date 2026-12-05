using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Huherko.FakeSmtp.Hubs
{
    /// <summary>
    /// Kto jest teraz podłączony do huba powiadomień (etap 6, ADR-023). Na tej liście <see cref="NotificationsSender"/>
    /// liczy, którzy użytkownicy mają w zakresie zmienione wiadomości. Singleton.
    /// </summary>
    public sealed class ConnectedUsersRegistry
    {
        private readonly ConcurrentDictionary<string, Guid> connections = new ConcurrentDictionary<string, Guid>(StringComparer.Ordinal);

        public void Add(string connectionId, Guid userId) => connections[connectionId] = userId;

        public void Remove(string connectionId) => connections.TryRemove(connectionId, out _);

        /// <summary>Unikalni użytkownicy z co najmniej jednym otwartym połączeniem.</summary>
        public IReadOnlyList<Guid> GetConnectedUserIds() => connections.Values.Distinct().ToArray();
    }
}
