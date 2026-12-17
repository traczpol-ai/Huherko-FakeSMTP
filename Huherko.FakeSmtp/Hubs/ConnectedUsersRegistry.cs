using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.SignalR;

namespace Huherko.FakeSmtp.Hubs
{
    /// <summary>
    /// Kto jest teraz podłączony do huba powiadomień (etap 6, ADR-023). Na tej liście <see cref="NotificationsSender"/>
    /// liczy, którzy użytkownicy mają w zakresie zmienione wiadomości. Singleton.
    /// </summary>
    public sealed class ConnectedUsersRegistry
    {
        private readonly ConcurrentDictionary<string, Guid> connections = new ConcurrentDictionary<string, Guid>(StringComparer.Ordinal);

        /// <summary>R5-001: kontekst połączenia (claimy z chwili podłączenia), żeby <see cref="HubConnectionRevalidator"/> mógł je przerwać.</summary>
        private readonly ConcurrentDictionary<string, HubCallerContext> contexts = new ConcurrentDictionary<string, HubCallerContext>(StringComparer.Ordinal);

        public void Add(string connectionId, Guid userId) => connections[connectionId] = userId;

        public void Add(string connectionId, Guid userId, HubCallerContext context)
        {
            connections[connectionId] = userId;
            if (context != null)
            {
                contexts[connectionId] = context;
            }
        }

        public void Remove(string connectionId)
        {
            connections.TryRemove(connectionId, out _);
            contexts.TryRemove(connectionId, out _);
        }

        /// <summary>Połączenia, dla których znamy kontekst (do ponownej weryfikacji uwierzytelnienia).</summary>
        public IReadOnlyList<KeyValuePair<string, HubCallerContext>> GetTrackedConnections() => contexts.ToArray();

        /// <summary>Unikalni użytkownicy z co najmniej jednym otwartym połączeniem.</summary>
        public IReadOnlyList<Guid> GetConnectedUserIds() => connections.Values.Distinct().ToArray();
    }
}
