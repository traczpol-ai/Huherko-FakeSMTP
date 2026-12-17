using System;
using System.Text;

namespace LumiSoft.Net.AUTH
{
    /// <summary>
    /// Implements "XOAUTH2" server mechanism (RA-008). The client sends "user=&lt;login&gt;\x01auth=Bearer &lt;token&gt;\x01\x01".
    /// The access token is delivered to the <b>Authenticate</b> event in the Password property; the host decides what a token is.
    /// </summary>
    public class AUTH_SASL_ServerMechanism_XOAuth2 : AUTH_SASL_ServerMechanism
    {
        private bool   m_IsCompleted     = false;
        private bool   m_IsAuthenticated = false;
        private bool   m_RequireSSL      = false;
        private string m_UserName        = "";

        /// <summary>
        /// Default constructor.
        /// </summary>
        /// <param name="requireSSL">Specifies if this mechanism is available to SSL connections only.</param>
        public AUTH_SASL_ServerMechanism_XOAuth2(bool requireSSL)
        {
            m_RequireSSL = requireSSL;
        }

        /// <summary>
        /// Resets any authentication state data.
        /// </summary>
        public override void Reset()
        {
            m_IsCompleted     = false;
            m_IsAuthenticated = false;
            m_UserName        = "";
        }

        /// <summary>
        /// Continues authentication process.
        /// </summary>
        /// <param name="clientResponse">Client sent SASL response.</param>
        /// <returns>Returns challenge to send to the client or null if authentication has completed.</returns>
        public override byte[] Continue(byte[] clientResponse)
        {
            if(clientResponse == null){
                throw new ArgumentNullException("clientResponse");
            }

            // No initial response: ask for it with an empty challenge.
            if(clientResponse.Length == 0){
                return new byte[0];
            }

            string user  = null;
            string token = null;
            foreach(string field in Encoding.UTF8.GetString(clientResponse).Split('\u0001')){
                if(field.StartsWith("user=",StringComparison.Ordinal)){
                    user = field.Substring(5);
                }
                else if(field.StartsWith("auth=Bearer ",StringComparison.OrdinalIgnoreCase)){
                    token = field.Substring(12).Trim();
                }
            }

            if(!string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(token)){
                m_UserName = user;
                AUTH_e_Authenticate result = OnAuthenticate("",user,token);
                m_IsAuthenticated = result.IsAuthenticated;
            }

            m_IsCompleted = true;

            return null;
        }

        /// <summary>
        /// Gets if the authentication exchange has completed.
        /// </summary>
        public override bool IsCompleted
        {
            get{ return m_IsCompleted; }
        }

        /// <summary>
        /// Gets if user has authenticated sucessfully.
        /// </summary>
        public override bool IsAuthenticated
        {
            get{ return m_IsAuthenticated; }
        }

        /// <summary>
        /// Returns always "XOAUTH2".
        /// </summary>
        public override string Name
        {
            get { return "XOAUTH2"; }
        }

        /// <summary>
        /// Gets if specified SASL mechanism is available only to SSL connection.
        /// </summary>
        public override bool RequireSSL
        {
            get{ return m_RequireSSL; }
        }

        /// <summary>
        /// Gets user login name.
        /// </summary>
        public override string UserName
        {
            get{ return m_UserName; }
        }

        /// <summary>
        /// Is called when the mechanism needs to authenticate the user. Password holds the access token.
        /// </summary>
        public event EventHandler<AUTH_e_Authenticate> Authenticate = null;

        private AUTH_e_Authenticate OnAuthenticate(string authorizationID,string userName,string token)
        {
            AUTH_e_Authenticate retVal = new AUTH_e_Authenticate(authorizationID,userName,token);

            if(this.Authenticate != null){
                this.Authenticate(this,retVal);
            }

            return retVal;
        }
    }
}
