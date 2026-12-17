using System;
using System.Text;

namespace Huherko.FakeSmtp.Server.MailAccess
{
    /// <summary>RA-008: odczyt odpowiedzi klienta XOAUTH2: <c>user=&lt;login&gt;\x01auth=Bearer &lt;token&gt;\x01\x01</c>.</summary>
    public static class XOAuth2Parser
    {
        public const string MechanismName = "XOAUTH2";

        public static bool TryParseBase64(string base64, out string userName, out string token)
        {
            userName = null;
            token = null;
            if (string.IsNullOrEmpty(base64))
            {
                return false;
            }

            try
            {
                return TryParse(Encoding.UTF8.GetString(Convert.FromBase64String(base64)), out userName, out token);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        public static bool TryParse(string response, out string userName, out string token)
        {
            userName = null;
            token = null;
            if (string.IsNullOrEmpty(response))
            {
                return false;
            }

            foreach (string field in response.Split('\u0001'))
            {
                if (field.StartsWith("user=", StringComparison.Ordinal))
                {
                    userName = field.Substring(5);
                }
                else if (field.StartsWith("auth=Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    token = field.Substring(12).Trim();
                }
            }

            return !string.IsNullOrEmpty(userName) && !string.IsNullOrEmpty(token);
        }
    }
}
