using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Huherko.FakeSmtp.Service;

namespace Huherko.FakeSmtp.Server.Branding
{
    /// <summary>Zapisany branding instancji (plik JSON w katalogu danych).</summary>
    public sealed class BrandingState
    {
        public string InstanceName { get; set; }

        /// <summary>Nazwa pliku logo w katalogu branding (logo.png, logo.jpg albo logo.svg); null = logo domyślne.</summary>
        public string LogoFile { get; set; }

        public string LogoContentType { get; set; }

        /// <summary>Zmienia się przy każdej zmianie; trafia do adresu logo, żeby przeglądarka nie trzymała starego.</summary>
        public long Version { get; set; }
    }

    /// <summary>Branding data; the public fields are also in the anonymous GET api/branding (sign-in page).</summary>
    public sealed class BrandingView
    {
        public string ProductName { get; init; }
        public string DefaultProductName { get; init; }
        public bool IsCustomName { get; init; }
        public bool HasLogo { get; init; }

        /// <summary>Relative address of the logo (with a version number) or null.</summary>
        public string LogoUrl { get; init; }

        /// <summary>
        /// Whether the data directory allows the branding to be saved (an administrator cannot change it in read-only
        /// mode).
        /// </summary>
        public bool CanEdit { get; init; }

        public int MaxLogoBytes { get; init; } = BrandingService.MaxLogoBytes;
    }

    public sealed class BrandingLogo
    {
        public byte[] Content { get; init; }
        public string ContentType { get; init; }
        public long Version { get; init; }
    }

    public sealed class BrandingResult
    {
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public bool NotEditable { get; init; }
        public BrandingView View { get; init; }
        public bool Succeeded => Errors.Count == 0 && !NotEditable;
    }

    /// <summary>
    /// Własna nazwa instancji i logo (ADR-071). Dane leżą w katalogu danych obok appsettings.json edytowanego w panelu
    /// (<c>branding/branding.json</c> i <c>branding/logo.*</c>), więc przeżywają aktualizację programu i MSI. Logo przechodzi
    /// sprawdzenie typu po zawartości (PNG, JPEG, SVG); SVG jest oczyszczany z elementów i atrybutów mogących wykonać kod albo
    /// pobrać zasoby z zewnątrz.
    /// </summary>
    public class BrandingService
    {
        public const string DefaultProductName = "Huherko FakeSMTP";
        public const int MaxNameLength = 60;
        public const int MaxLogoBytes = 512 * 1024;
        public const int MaxRasterSide = 4096;
        public const string Directory = "branding";

        private static readonly Lock FileLock = new();
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
        private static readonly XNamespace SvgNs = "http://www.w3.org/2000/svg";
        private const string XlinkNs = "http://www.w3.org/1999/xlink";
        private const string XmlNs = "http://www.w3.org/XML/1998/namespace";

        private static readonly HashSet<string> AllowedSvgElements = new(StringComparer.Ordinal)
        {
            "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "tspan", "defs",
            "linearGradient", "radialGradient", "stop", "clipPath", "mask", "title", "desc", "use", "symbol",
        };

        private static readonly Regex ExternalUrl = new(@"url\(\s*['""]?\s*(?!#)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly IHostingEnvironmentHelper hosting;

        public BrandingService(IHostingEnvironmentHelper hosting)
        {
            this.hosting = hosting;
        }

        private string DataDir
        {
            get
            {
                if (!hosting.SettingsAreEditable)
                {
                    return null;
                }

                string settingsFile = hosting.GetEditableSettingsFilePath();
                return string.IsNullOrEmpty(settingsFile) ? null : Path.GetDirectoryName(Path.GetFullPath(settingsFile));
            }
        }

        public bool CanEdit => DataDir != null;

        private string BrandingDir => DataDir == null ? null : Path.Combine(DataDir, Directory);

        private string StatePath => BrandingDir == null ? null : Path.Combine(BrandingDir, "branding.json");

        private BrandingState Load()
        {
            string path = StatePath;
            if (path == null || !File.Exists(path))
            {
                return new BrandingState();
            }

            try
            {
                return JsonSerializer.Deserialize<BrandingState>(File.ReadAllText(path)) ?? new BrandingState();
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                return new BrandingState();
            }
        }

        private BrandingView ToView(BrandingState state)
        {
            bool hasLogo = !string.IsNullOrEmpty(state.LogoFile) && BrandingDir != null && File.Exists(Path.Combine(BrandingDir, state.LogoFile));
            bool custom = !string.IsNullOrWhiteSpace(state.InstanceName);
            return new BrandingView
            {
                ProductName = custom ? state.InstanceName : DefaultProductName,
                DefaultProductName = DefaultProductName,
                IsCustomName = custom,
                HasLogo = hasLogo,
                LogoUrl = hasLogo ? "api/branding/logo?v=" + state.Version : null,
                CanEdit = CanEdit,
            };
        }

        public BrandingView GetView()
        {
            lock (FileLock)
            {
                return ToView(Load());
            }
        }

        public BrandingLogo GetLogo()
        {
            lock (FileLock)
            {
                BrandingState state = Load();
                if (string.IsNullOrEmpty(state.LogoFile) || BrandingDir == null)
                {
                    return null;
                }

                // Nazwa pliku pochodzi z naszego JSON, ale sprawdzamy ją tak, jakby pochodziła od użytkownika.
                if (!IsKnownLogoFile(state.LogoFile))
                {
                    return null;
                }

                string path = Path.Combine(BrandingDir, state.LogoFile);
                if (!File.Exists(path))
                {
                    return null;
                }

                return new BrandingLogo { Content = File.ReadAllBytes(path), ContentType = ContentTypeFor(state.LogoFile), Version = state.Version };
            }
        }

        private static bool IsKnownLogoFile(string file) => file is "logo.png" or "logo.jpg" or "logo.svg";

        private static string ContentTypeFor(string file) => file switch
        {
            "logo.png" => "image/png",
            "logo.jpg" => "image/jpeg",
            _ => "image/svg+xml",
        };

        /// <summary>Zwraca null, gdy nazwa jest poprawna (pusta = nazwa domyślna), albo komunikat błędu.</summary>
        public static string ValidateName(string name, out string normalized)
        {
            normalized = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            if (normalized == null)
            {
                return null;
            }

            if (normalized.Length > MaxNameLength)
            {
                return $"The instance name can have at most {MaxNameLength} characters.";
            }

            if (normalized.Any(c => char.IsControl(c) || c is '<' or '>'))
            {
                return "The instance name cannot contain control characters, '<' or '>'.";
            }

            return null;
        }

        private BrandingResult NotEditable() => new() { NotEditable = true, Errors = new[] { "Settings cannot be saved on this instance (read-only data directory)." }, View = GetView() };

        private BrandingResult Failure(params string[] errors) => new() { Errors = errors, View = GetView() };

        private void Save(BrandingState state)
        {
            System.IO.Directory.CreateDirectory(BrandingDir);
            state.Version = DateTime.UtcNow.Ticks;
            string tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, Json));
            File.Move(tmp, StatePath, overwrite: true);
        }

        public BrandingResult SetName(string name)
        {
            string error = ValidateName(name, out string normalized);
            if (error != null)
            {
                return Failure(error);
            }

            lock (FileLock)
            {
                if (!CanEdit)
                {
                    return NotEditable();
                }

                BrandingState state = Load();
                state.InstanceName = normalized;
                Save(state);
                return new BrandingResult { View = ToView(state) };
            }
        }

        /// <summary>Zapisuje logo po sprawdzeniu zawartości; SVG jest oczyszczany przed zapisem.</summary>
        public BrandingResult SetLogo(byte[] data)
        {
            string error = ValidateLogo(data, out byte[] clean, out string file);
            if (error != null)
            {
                return Failure(error);
            }

            lock (FileLock)
            {
                if (!CanEdit)
                {
                    return NotEditable();
                }

                BrandingState state = Load();
                System.IO.Directory.CreateDirectory(BrandingDir);
                DeleteLogoFiles();
                File.WriteAllBytes(Path.Combine(BrandingDir, file), clean);
                state.LogoFile = file;
                state.LogoContentType = ContentTypeFor(file);
                Save(state);
                return new BrandingResult { View = ToView(state) };
            }
        }

        public BrandingResult RemoveLogo()
        {
            lock (FileLock)
            {
                if (!CanEdit)
                {
                    return NotEditable();
                }

                BrandingState state = Load();
                DeleteLogoFiles();
                state.LogoFile = null;
                state.LogoContentType = null;
                Save(state);
                return new BrandingResult { View = ToView(state) };
            }
        }

        /// <summary>Przywraca branding domyślny (usuwa nazwę i logo).</summary>
        public BrandingResult Reset()
        {
            lock (FileLock)
            {
                if (!CanEdit)
                {
                    return NotEditable();
                }

                DeleteLogoFiles();
                if (File.Exists(StatePath))
                {
                    File.Delete(StatePath);
                }

                return new BrandingResult { View = ToView(new BrandingState()) };
            }
        }

        private void DeleteLogoFiles()
        {
            foreach (string name in new[] { "logo.png", "logo.jpg", "logo.svg" })
            {
                string path = Path.Combine(BrandingDir, name);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }

        /// <summary>Hash SHA-256 (do audytu; sama treść logo nie trafia do dziennika).</summary>
        public static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

        /// <summary>Sprawdza typ po zawartości (nie po nazwie ani nagłówku). Zwraca komunikat błędu albo null.</summary>
        public static string ValidateLogo(byte[] data, out byte[] clean, out string file)
        {
            clean = null;
            file = null;
            if (data == null || data.Length == 0)
            {
                return "Choose a logo file.";
            }

            if (data.Length > MaxLogoBytes)
            {
                return $"The logo can be at most {MaxLogoBytes / 1024} KB.";
            }

            if (IsPng(data))
            {
                int w = ReadInt(data, 16), h = ReadInt(data, 20);
                if (w < 1 || h < 1 || w > MaxRasterSide || h > MaxRasterSide)
                {
                    return $"The PNG logo must be between 1 and {MaxRasterSide} pixels on each side.";
                }

                clean = data;
                file = "logo.png";
                return null;
            }

            if (data.Length > 4 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            {
                clean = data;
                file = "logo.jpg";
                return null;
            }

            string svgError = SanitizeSvg(data, out byte[] svg);
            if (svgError != null)
            {
                return svgError;
            }

            clean = svg;
            file = "logo.svg";
            return null;
        }

        private static bool IsPng(byte[] d) =>
            d.Length >= 24 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47 && d[4] == 0x0D && d[5] == 0x0A && d[6] == 0x1A && d[7] == 0x0A
            && d[12] == (byte)'I' && d[13] == (byte)'H' && d[14] == (byte)'D' && d[15] == (byte)'R';

        private static int ReadInt(byte[] d, int offset) => (d[offset] << 24) | (d[offset + 1] << 16) | (d[offset + 2] << 8) | d[offset + 3];

        /// <summary>
        /// Zostawia tylko bezpieczne elementy grafiki wektorowej (bez script, style, foreignObject, image, a, animacji),
        /// usuwa atrybuty zdarzeń i wszystkie odwołania poza dokument (href inny niż #id, url() inny niż #id, javascript:, data:).
        /// </summary>
        public static string SanitizeSvg(byte[] data, out byte[] result)
        {
            result = null;
            XDocument doc;
            try
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000 };
                using var stream = new MemoryStream(data);
                using var reader = XmlReader.Create(stream, settings);
                doc = XDocument.Load(reader);
            }
            catch (Exception e) when (e is XmlException or InvalidOperationException)
            {
                return "The file is not a PNG, JPEG or valid SVG image.";
            }

            if (doc.Root == null || doc.Root.Name != SvgNs + "svg")
            {
                return "The file is not a PNG, JPEG or valid SVG image.";
            }

            doc.DescendantNodes().OfType<XComment>().ToList().ForEach(c => c.Remove());
            doc.DescendantNodes().OfType<XProcessingInstruction>().ToList().ForEach(p => p.Remove());

            foreach (XElement element in doc.Root.Descendants().ToList())
            {
                if (element.Name.Namespace != SvgNs || !AllowedSvgElements.Contains(element.Name.LocalName))
                {
                    element.Remove();
                }
            }

            foreach (XElement element in doc.Root.DescendantsAndSelf())
            {
                foreach (XAttribute attribute in element.Attributes().ToList())
                {
                    if (!IsSafeAttribute(attribute))
                    {
                        attribute.Remove();
                    }
                }
            }

            var writerSettings = new XmlWriterSettings { OmitXmlDeclaration = true, Encoding = new UTF8Encoding(false), Indent = false };
            using var output = new MemoryStream();
            using (var writer = XmlWriter.Create(output, writerSettings))
            {
                doc.Root.WriteTo(writer);
            }

            result = output.ToArray();
            return result.Length > MaxLogoBytes ? $"The logo can be at most {MaxLogoBytes / 1024} KB." : null;
        }

        private static bool IsSafeAttribute(XAttribute attribute)
        {
            string value = attribute.Value ?? string.Empty;
            if (attribute.IsNamespaceDeclaration)
            {
                return value == SvgNs.NamespaceName || value == XlinkNs;
            }

            string ns = attribute.Name.NamespaceName;
            string name = attribute.Name.LocalName.ToLowerInvariant();
            if (name.StartsWith("on", StringComparison.Ordinal) || (ns.Length > 0 && ns != XlinkNs && ns != XmlNs))
            {
                return false;
            }

            if (name == "href")
            {
                return value.StartsWith('#');
            }

            string lower = value.ToLowerInvariant();
            return !(lower.Contains("javascript:") || lower.Contains("data:") || lower.Contains("expression(") || lower.Contains("@import") || ExternalUrl.IsMatch(value));
        }
    }
}
