using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Net;
using System.Text;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>Przykładowa wiadomość do testu reguły (nic nie jest zapisywane).</summary>
    public sealed class AccessSampleMessage
    {
        public string EnvelopeFrom { get; set; }
        public string HeaderFrom { get; set; }
        public List<string> Recipients { get; set; } = new List<string>();
        public string ClientAddress { get; set; }
        public string LocalAddress { get; set; }
        public int? LocalPort { get; set; }
    }

    /// <summary>
    /// ADR-054: test reguły na danych przykładowych tym samym predykatem co zapytania do bazy
    /// (<see cref="IMessageAccessService.GetScopePredicate"/>), a nie drugą implementacją dopasowania.
    /// Jedyna różnica to funkcja <see cref="AclDbFunctions.BytesBetween"/>, która w pamięci jest podmieniana
    /// na to samo porównanie bajt po bajcie, które wykonuje SQLite.
    /// </summary>
    public static class AccessExpressionTester
    {
        public const int MaxSamples = 100;

        public static Message BuildMessage(AccessSampleMessage sample)
        {
            IPAddress ip = null;
            if (!string.IsNullOrWhiteSpace(sample.ClientAddress) && !IPAddress.TryParse(sample.ClientAddress.Trim(), out ip))
            {
                throw new ArgumentException("Client address is not a valid IP address.");
            }

            string from = string.IsNullOrWhiteSpace(sample.HeaderFrom) ? null : sample.HeaderFrom.Trim();
            if (from != null && (from.Contains('\r') || from.Contains('\n')))
            {
                throw new ArgumentException("Header From cannot contain line breaks.");
            }

            byte[] data = Encoding.UTF8.GetBytes((from == null ? string.Empty : "From: " + from + "\r\n") + "Subject: sample\r\n\r\nsample\r\n");
            var recipients = (sample.Recipients ?? new List<string>()).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).ToArray();
            var message = new Message { Id = Guid.NewGuid(), Data = data };
            MessageAclDataBuilder.Populate(message, new MessageAclInput
            {
                Source = MessageAclDataSource.Smtp,
                Data = data,
                EnvelopeKnown = true,
                EnvelopeFrom = string.IsNullOrWhiteSpace(sample.EnvelopeFrom) ? null : sample.EnvelopeFrom.Trim(),
                EnvelopeRecipients = recipients,
                DeliveredTo = recipients,
                ConnectionKnown = ip != null,
                ClientAddress = ip,
                LocalEndpointKnown = sample.LocalPort != null,
                LocalEndPoint = sample.LocalPort == null ? null
                    : new IPEndPoint(string.IsNullOrWhiteSpace(sample.LocalAddress) ? IPAddress.Any : IPAddress.Parse(sample.LocalAddress.Trim()), sample.LocalPort.Value),
                AuthenticationKnown = true,
            });
            return message;
        }

        public static bool Matches(Expression<Func<Message, bool>> predicate, Message message)
        {
            var rewritten = (Expression<Func<Message, bool>>)new BytesBetweenRewriter().Visit(predicate);
            return rewritten.Compile()(message);
        }

        private static bool BytesBetweenInMemory(byte[] value, byte[] start, byte[] end) =>
            value != null && value.AsSpan().SequenceCompareTo(start) >= 0 && value.AsSpan().SequenceCompareTo(end) <= 0;

        private static bool BytesEqualInMemory(byte[] a, byte[] b) =>
            a != null && b != null && a.AsSpan().SequenceEqual(b);

        private sealed class BytesBetweenRewriter : ExpressionVisitor
        {
            // W SQL porównanie BLOB-ów jest po wartości; w pamięci == na byte[] porównywałoby referencje.
            protected override Expression VisitBinary(BinaryExpression node)
            {
                if (node.NodeType == ExpressionType.Equal && node.Left.Type == typeof(byte[]) && node.Right.Type == typeof(byte[]))
                {
                    return Expression.Call(typeof(AccessExpressionTester).GetMethod(nameof(BytesEqualInMemory),
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!, Visit(node.Left), Visit(node.Right));
                }

                return base.VisitBinary(node);
            }

            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                if (node.Method.DeclaringType == typeof(AclDbFunctions) && node.Method.Name == nameof(AclDbFunctions.BytesBetween))
                {
                    return Expression.Call(typeof(AccessExpressionTester).GetMethod(nameof(BytesBetweenInMemory),
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!, node.Arguments);
                }

                return base.VisitMethodCall(node);
            }
        }
    }
}
