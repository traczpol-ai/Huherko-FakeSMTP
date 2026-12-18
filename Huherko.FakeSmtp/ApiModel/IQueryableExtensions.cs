using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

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
    }
}