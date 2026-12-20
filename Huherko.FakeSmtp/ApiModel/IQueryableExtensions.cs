using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace Huherko.FakeSmtp.ApiModel
{
    public static class QueryableExtensions
    {
        public static PagedResult<T> GetPaged<T>(this IEnumerable<T> query,
            int page, int pageSize) where T : class
        {
            var result = new PagedResult<T>
            {
                CurrentPage = page,
                PageSize = pageSize,
                RowCount = query.Count()
            };


            var pageCount = (double)result.RowCount / pageSize;
            result.PageCount = (int)Math.Ceiling(pageCount);

            var skip = (page - 1) * pageSize;
            result.Results = query.Skip(skip).Take(pageSize).ToList();

            return result;
        }

        /// <summary>
        /// QA-003: paging done by the database (COUNT, then OFFSET/LIMIT of one page) and the per-row mapping applied
        /// only to the rows of that page. Calling <see cref="GetPaged{T}(IEnumerable{T}, int, int)"/> on a query
        /// materialised the whole mailbox for every request, so a page of 50 cost O(mailbox size).
        /// </summary>
        public static PagedResult<TResult> GetPaged<TSource, TResult>(this IQueryable<TSource> query,
            int page, int pageSize, Func<TSource, TResult> map) where TResult : class
        {
            var result = new PagedResult<TResult>
            {
                CurrentPage = page,
                PageSize = pageSize,
                RowCount = query.Count()
            };

            result.PageCount = (int)Math.Ceiling((double)result.RowCount / pageSize);
            var skip = (long)(page - 1) * pageSize;
            result.Results = query.Skip((int)Math.Min(skip, int.MaxValue)).Take(pageSize).AsEnumerable().Select(map).ToList();
            return result;
        }

        /// <summary>
        /// PERF-001: like <see cref="GetPaged{TSource, TResult}(IQueryable{TSource}, int, int, Func{TSource, TResult})"/>, but the page is
        /// selected in two steps. The first step sorts and pages only the row ids, so the sort never carries the wide columns (BodyText,
        /// MimeMetadata, recipients) of every message of the folder; the second fetches the full rows of just that page by primary key and
        /// restores the order. The result is identical, the cost no longer grows with the size of the mailbox.
        /// </summary>
        public static PagedResult<TResult> GetPaged<TSource, TResult>(this IQueryable<TSource> query,
            int page, int pageSize, Expression<Func<TSource, Guid>> idSelector, Func<TSource, TResult> map) where TResult : class
        {
            var result = new PagedResult<TResult>
            {
                CurrentPage = page,
                PageSize = pageSize,
                RowCount = query.Count()
            };

            result.PageCount = (int)Math.Ceiling((double)result.RowCount / pageSize);
            var skip = (long)(page - 1) * pageSize;
            List<Guid> ids = query.Select(idSelector).Skip((int)Math.Min(skip, int.MaxValue)).Take(pageSize).ToList();
            if (ids.Count == 0)
            {
                result.Results = new List<TResult>();
                return result;
            }

            var idParameter = idSelector.Parameters[0];
            var idBody = idSelector.Body;
            var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), new[] { typeof(Guid) }, Expression.Constant(ids), idBody);
            var predicate = Expression.Lambda<Func<TSource, bool>>(contains, idParameter);
            var compiledId = idSelector.Compile();
            var rows = query.Where(predicate).AsEnumerable().ToDictionary(compiledId);
            result.Results = ids.Where(rows.ContainsKey).Select(id => map(rows[id])).ToList();
            return result;
        }
    }
}