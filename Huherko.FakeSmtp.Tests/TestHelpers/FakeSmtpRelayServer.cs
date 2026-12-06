using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Huherko.FakeSmtp.Tests.TestHelpers
{
    /// <summary>
    /// Etap 10b: minimalny serwer SMTP (bez TLS i AUTH) udający zewnętrzny relay. Liczy połączenia i zapisuje
    /// adresy RCPT TO, żeby testy mogły sprawdzić, że przy wyłączonym relay nic do niego nie dotarło.
    /// </summary>
    public sealed class FakeSmtpRelayServer : IDisposable
    {
        private readonly TcpListener listener;
        private readonly CancellationTokenSource cts = new();
        private int connections;

        public FakeSmtpRelayServer()
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        public int Port { get; }

        public int Connections => Volatile.Read(ref connections);

        public ConcurrentQueue<string> Recipients { get; } = new();

        public ConcurrentQueue<string> Messages { get; } = new();

        /// <summary>Adresy MAIL FROM (ADR-049: test koperty przy wysyłce surowego EML).</summary>
        public ConcurrentQueue<string> MailFrom { get; } = new();

        private async Task AcceptLoop()
        {
            while (!cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cts.Token);
                }
                catch
                {
                    return;
                }

                Interlocked.Increment(ref connections);
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var reader = new StreamReader(stream, Encoding.ASCII);
                    var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                    await writer.WriteLineAsync("220 fake-relay ESMTP");
                    string line;
                    while ((line = await reader.ReadLineAsync(cts.Token)) != null)
                    {
                        string upper = line.ToUpperInvariant();
                        if (upper.StartsWith("EHLO"))
                        {
                            await writer.WriteLineAsync("250-fake-relay");
                            await writer.WriteLineAsync("250 8BITMIME");
                        }
                        else if (upper.StartsWith("MAIL FROM"))
                        {
                            MailFrom.Enqueue(line.Substring(line.IndexOf(':') + 1).Trim().Trim('<', '>').Split('>')[0]);
                            await writer.WriteLineAsync("250 OK");
                        }
                        else if (upper.StartsWith("HELO") || upper.StartsWith("RSET") || upper.StartsWith("NOOP"))
                        {
                            await writer.WriteLineAsync("250 OK");
                        }
                        else if (upper.StartsWith("RCPT TO"))
                        {
                            Recipients.Enqueue(line.Substring(line.IndexOf(':') + 1).Trim().Trim('<', '>').Split('>')[0]);
                            await writer.WriteLineAsync("250 OK");
                        }
                        else if (upper == "DATA")
                        {
                            await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                            var data = new StringBuilder();
                            string dataLine;
                            while ((dataLine = await reader.ReadLineAsync(cts.Token)) != null && dataLine != ".")
                            {
                                data.AppendLine(dataLine);
                            }

                            Messages.Enqueue(data.ToString());
                            await writer.WriteLineAsync("250 OK queued");
                        }
                        else if (upper == "QUIT")
                        {
                            await writer.WriteLineAsync("221 Bye");
                            return;
                        }
                        else
                        {
                            await writer.WriteLineAsync("502 Not implemented");
                        }
                    }
                }
                catch
                {
                    // Połączenie zerwane przez klienta albo zamknięcie serwera.
                }
            }
        }

        public void Dispose()
        {
            cts.Cancel();
            listener.Stop();
        }
    }
}
