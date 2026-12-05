using System;
using System.Data;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>
    /// Funkcje dostępne tylko w zapytaniach LINQ tłumaczonych na SQL (etap 5c). EF Core nie tłumaczy porównań
    /// <c>byte[]</c> większe/mniejsze, a zakres CIDR na <c>Message.ClientAddressBytes</c> (16 bajtów, ADR-021)
    /// to porównanie BLOB-ów (SQLite porównuje je bajt po bajcie, jak <c>memcmp</c>).
    /// </summary>
    public static class AclDbFunctions
    {
        private static readonly RelationalTypeMapping BoolMapping = new BoolTypeMapping("INTEGER", DbType.Boolean);

        /// <summary>SQL: <c>value &gt;= start AND value &lt;= end</c>. <c>NULL</c> nie należy do żadnego zakresu.</summary>
        public static bool BytesBetween(byte[] value, byte[] start, byte[] end) =>
            throw new InvalidOperationException("AclDbFunctions.BytesBetween działa tylko w zapytaniach tłumaczonych na SQL.");

        internal static void Register(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDbFunction(typeof(AclDbFunctions).GetMethod(nameof(BytesBetween)))
                .HasTranslation(args =>
                {
                    var value = args[0];
                    var lower = new SqlBinaryExpression(ExpressionType.GreaterThanOrEqual, value, args[1], typeof(bool), BoolMapping);
                    var upper = new SqlBinaryExpression(ExpressionType.LessThanOrEqual, value, args[2], typeof(bool), BoolMapping);
                    return new SqlBinaryExpression(ExpressionType.AndAlso, lower, upper, typeof(bool), BoolMapping);
                });
        }
    }
}
