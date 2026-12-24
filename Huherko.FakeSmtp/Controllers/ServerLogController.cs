using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Service;
using System.Collections.Generic;
using System.Linq;

namespace Huherko.FakeSmtp.Controllers
{
    [Route("api/[controller]")]
    [Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.AdminOnlyPolicy)] // etap 4: tylko Administrator
    [ApiController]
    public class ServerLogController : Controller
    {
        private readonly ServerLogService _serverLogService;

        public ServerLogController(ServerLogService serverLogService)
        {
            _serverLogService = serverLogService;
        }

        /// <summary>
        /// Gets all server logs currently in memory (formatted as text).
        /// </summary>
        /// <returns>Server logs as plain text</returns>
        [HttpGet]
        public string GetLogs()
        {
            return _serverLogService.GetAllLogs();
        }

        /// <summary>
        /// Gets structured log entries with optional filtering.
        /// </summary>
        /// <param name="level">Optional log level filter (e.g., "Information", "Warning", "Error")</param>
        /// <param name="source">Optional source filter</param>
        /// <param name="search">Optional text search filter</param>
        /// <param name="days">Optional: only entries from the last N days (1-31)</param>
        /// <param name="from">Optional: only entries at or after this time</param>
        /// <param name="to">Optional: only entries at or before this time</param>
        /// <returns>Array of structured log entries</returns>
        [HttpGet("entries")]
        public IEnumerable<LogEntry> GetLogEntries(string level = null, string source = null, string search = null, int? days = null, System.DateTime? from = null, System.DateTime? to = null)
        {
            var entries = _serverLogService.GetAllLogEntries();

            // Apply filters
            if (days.HasValue)
            {
                var d = System.Math.Clamp(days.Value, 1, ServerLogService.MaxRetentionDays);
                var cutoff = System.DateTime.Now.AddDays(-d);
                entries = entries.Where(e => e.Timestamp >= cutoff);
            }
            if (from.HasValue) entries = entries.Where(e => e.Timestamp >= from.Value);
            if (to.HasValue) entries = entries.Where(e => e.Timestamp <= to.Value);
            if (!string.IsNullOrEmpty(level))
            {
                entries = entries.Where(e => e.Level.Equals(level, System.StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrEmpty(source))
            {
                entries = entries.Where(e => e.Source.Equals(source, System.StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrEmpty(search))
            {
                entries = entries.Where(e => 
                    e.Message.Contains(search, System.StringComparison.OrdinalIgnoreCase) ||
                    e.Exception.Contains(search, System.StringComparison.OrdinalIgnoreCase));
            }

            return entries;
        }

        /// <summary>
        /// Gets distinct log sources currently in the log buffer.
        /// </summary>
        /// <returns>Array of unique source names</returns>
        [HttpGet("sources")]
        public IEnumerable<string> GetLogSources()
        {
            return _serverLogService.GetAllLogEntries()
                .Select(e => e.Source)
                .Distinct()
                .OrderBy(s => s);
        }

        /// <summary>
        /// Gets distinct log levels currently in the log buffer.
        /// </summary>
        /// <returns>Array of unique log levels</returns>
        [HttpGet("levels")]
        public IEnumerable<string> GetLogLevels()
        {
            return _serverLogService.GetAllLogEntries()
                .Select(e => e.Level)
                .Distinct()
                .OrderBy(l => l);
        }

        /// <summary>
        /// Clears all server logs from memory.
        /// </summary>
        [HttpDelete]
        public void ClearLogs()
        {
            _serverLogService.Clear();
        }
    }
}
