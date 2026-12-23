using System;
using System.Collections.Generic;
using System.Linq;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Search;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>Flagi uprawnień eksportu (ADR-064): EXPORT_EML, EXPORT_MSG, EXPORT_PST, EXPORT_PDF, EXPORT_CSV, EXPORT_XLSX i eksport cudzych skrzynek.</summary>
    [Flags]
    public enum ExportFormats
    {
        None = 0,
        Eml = 1,
        Msg = 2,
        Pst = 4,
        Pdf = 8,
        Csv = 16,
        Xlsx = 32,

        /// <summary>Eksport wiadomości z zakresu innego użytkownika (EXPORT_OTHER_USERS). Nie daje żadnego formatu.</summary>
        OtherUsers = 64,
    }

    public static class ExportFormatNames
    {
        public static readonly ExportFormats AllFormats = ExportFormats.Eml | ExportFormats.Msg | ExportFormats.Pst | ExportFormats.Pdf | ExportFormats.Csv | ExportFormats.Xlsx;

        public static readonly string[] PermissionNames =
            { "EXPORT_EML", "EXPORT_MSG", "EXPORT_PST", "EXPORT_PDF", "EXPORT_CSV", "EXPORT_XLSX", "EXPORT_OTHER_USERS" };

        /// <summary>Format z nazwy ("csv", "XLSX", "EXPORT_PDF"); None, gdy nieznany.</summary>
        public static ExportFormats Parse(string name)
        {
            string n = (name ?? string.Empty).Trim().ToUpperInvariant();
            if (n.StartsWith("EXPORT_", StringComparison.Ordinal))
            {
                n = n.Substring("EXPORT_".Length);
            }

            return n switch
            {
                "EML" => ExportFormats.Eml,
                "MSG" => ExportFormats.Msg,
                "PST" => ExportFormats.Pst,
                "PDF" => ExportFormats.Pdf,
                "CSV" => ExportFormats.Csv,
                "XLSX" => ExportFormats.Xlsx,
                "OTHER_USERS" => ExportFormats.OtherUsers,
                _ => ExportFormats.None,
            };
        }

        /// <summary>Nazwy uprawnień z flag, np. <c>EXPORT_CSV</c>.</summary>
        public static string[] ToNames(ExportFormats flags)
        {
            var result = new List<string>();
            ExportFormats[] order = { ExportFormats.Eml, ExportFormats.Msg, ExportFormats.Pst, ExportFormats.Pdf, ExportFormats.Csv, ExportFormats.Xlsx, ExportFormats.OtherUsers };
            for (int i = 0; i < order.Length; i++)
            {
                if ((flags & order[i]) != 0)
                {
                    result.Add(PermissionNames[i]);
                }
            }

            return result.ToArray();
        }

        /// <summary>Flagi z listy nazw; nieznana nazwa zwraca false.</summary>
        public static bool TryFromNames(IEnumerable<string> names, out ExportFormats flags)
        {
            flags = ExportFormats.None;
            foreach (string name in names ?? Array.Empty<string>())
            {
                ExportFormats f = Parse(name);
                if (f == ExportFormats.None)
                {
                    return false;
                }

                flags |= f;
            }

            return true;
        }

        public static string Extension(ExportFormats format) => format switch
        {
            ExportFormats.Csv => "csv",
            ExportFormats.Xlsx => "xlsx",
            ExportFormats.Pdf => "pdf",
            ExportFormats.Pst => "pst",
            _ => "zip",
        };

        public static string ContentType(ExportFormats format) => format switch
        {
            ExportFormats.Csv => "text/csv; charset=utf-8",
            ExportFormats.Xlsx => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ExportFormats.Pdf => "application/pdf",
            ExportFormats.Pst => "application/vnd.ms-outlook",
            _ => "application/zip",
        };
    }

    /// <summary>Request for an export job (POST api/exports). Contains no message content.</summary>
    public sealed class ExportJobRequest
    {
        /// <summary>eml, msg, pst, pdf, csv or xlsx.</summary>
        public string Format { get; set; }

        /// <summary>selected (MessageIds), folders (Folders), search (SearchTerms/Search) or all.</summary>
        public string Mode { get; set; } = "selected";

        public Guid[] MessageIds { get; set; }

        /// <summary>Paths of folders of the user, e.g. Inbox or Projects/Alpha.</summary>
        public string[] Folders { get; set; }

        public bool IncludeSubfolders { get; set; }

        public string SearchTerms { get; set; }

        public MessageSearchQuery Search { get; set; }

        public DateTime? DateFrom { get; set; }

        public DateTime? DateTo { get; set; }

        /// <summary>Export of the messages of another user; needs EXPORT_OTHER_USERS.</summary>
        public Guid? TargetUserId { get; set; }

        /// <summary>Keys of the columns in order (CSV, XLSX). Empty = default set.</summary>
        public string[] Columns { get; set; }

        /// <summary>
        /// Options of the format: delimiter (comma|semicolon), bom (true|false), header (true|false), sheetPerFolder
        /// (true|false).
        /// </summary>
        public Dictionary<string, string> Options { get; set; }

        /// <summary>Template that fills the empty fields of the request.</summary>
        public Guid? TemplateId { get; set; }
    }

    public sealed class ExportJobView
    {
        public Guid Id { get; set; }

        public string Format { get; set; }

        public string Status { get; set; }

        public int TotalCount { get; set; }

        public int ProcessedCount { get; set; }

        public int ErrorCount { get; set; }

        public int ProgressPercent { get; set; }

        public string[] Messages { get; set; } = Array.Empty<string>();

        public string FileName { get; set; }

        public long FileSize { get; set; }

        public bool CanDownload { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime? FinishedAt { get; set; }

        public DateTime? ExpiresAt { get; set; }
    }

    public sealed class ExportColumnInfo
    {
        public string Key { get; set; }

        public string Label { get; set; }

        public bool IsDefault { get; set; }
    }

    public sealed class ExportTemplateView
    {
        public Guid Id { get; set; }

        public string Name { get; set; }

        public string Format { get; set; }

        public bool IsGlobal { get; set; }

        public string[] Columns { get; set; }

        public Dictionary<string, string> Options { get; set; }

        public string[] Folders { get; set; }

        public bool IncludeSubfolders { get; set; }

        public string SearchTerms { get; set; }

        public DateTime? DateFrom { get; set; }

        public DateTime? DateTo { get; set; }
    }

    public sealed class ExportTemplateInput
    {
        public string Name { get; set; }

        public string Format { get; set; }

        public bool IsGlobal { get; set; }

        public string[] Columns { get; set; }

        public Dictionary<string, string> Options { get; set; }

        public string[] Folders { get; set; }

        public bool IncludeSubfolders { get; set; }

        public string SearchTerms { get; set; }

        public DateTime? DateFrom { get; set; }

        public DateTime? DateTo { get; set; }
    }

    public enum ExportServiceOutcome
    {
        Ok,
        Invalid,
        Forbidden,
        NotFound,
    }

    public sealed class ExportServiceResult<T>
    {
        public ExportServiceOutcome Outcome { get; init; }

        public T Value { get; init; }

        public string[] Errors { get; init; } = Array.Empty<string>();

        public static ExportServiceResult<T> Ok(T value) => new() { Outcome = ExportServiceOutcome.Ok, Value = value };

        public static ExportServiceResult<T> Invalid(params string[] errors) => new() { Outcome = ExportServiceOutcome.Invalid, Errors = errors };

        public static ExportServiceResult<T> Forbidden(string error) => new() { Outcome = ExportServiceOutcome.Forbidden, Errors = new[] { error } };

        public static ExportServiceResult<T> NotFound() => new() { Outcome = ExportServiceOutcome.NotFound, Errors = new[] { "Not found." } };
    }
}
