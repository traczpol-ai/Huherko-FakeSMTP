using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Huherko.FakeSmtp.Server.Search
{
    /// <summary>Niepoprawne parametry wyszukiwania, sortowania lub stronicowania (etap 7) → 400 z listą pól.</summary>
    public class InvalidSearchQueryException : Exception
    {
        public InvalidSearchQueryException(IDictionary<string, string[]> errors)
            : base("Niepoprawne parametry wyszukiwania.")
        {
            Errors = errors;
        }

        public IDictionary<string, string[]> Errors { get; }
    }

    /// <summary>Zamienia <see cref="InvalidSearchQueryException"/> na <c>400 ValidationProblemDetails</c>.</summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
    public sealed class InvalidSearchQueryFilterAttribute : ExceptionFilterAttribute
    {
        public override void OnException(ExceptionContext context)
        {
            if (context.Exception is InvalidSearchQueryException invalid)
            {
                context.Result = new BadRequestObjectResult(new ValidationProblemDetails(invalid.Errors)
                {
                    Title = invalid.Message,
                    Status = 400,
                });
                context.ExceptionHandled = true;
            }
        }
    }
}
