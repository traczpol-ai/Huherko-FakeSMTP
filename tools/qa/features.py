"""Feature inventory for the stage 7 coverage matrix.

HTTP operations come from the OpenAPI document (inventory/openapi.json, generated from the running application and
checked against the controllers); everything else was found by reading the code and is listed here with the file that
implements it. `xunit` lists class-name fragments of the existing xUnit suite that exercise the feature; `pytest`
ids are attached by @pytest.mark.covers in tools/qa/tests. A feature with neither is reported as NOT TESTED.
"""

# id, area, name, evidence (code), xunit fragments
FEATURES = [
    # ---- SMTP server -------------------------------------------------------------------------------------------
    ("SMTP.receive", "SMTP", "Receive a message and store it", "smtpserver/Rnwood.SmtpServer, Server/FakeSmtpServer.cs", ["Server.MimeParsing", "SmtpServer."]),
    ("SMTP.html_and_alternative", "SMTP", "HTML / multipart alternative bodies", "Server/MimeProcessingService.cs", []),
    ("SMTP.multiple_recipients", "SMTP", "Several recipients in one transaction", "Server/MailboxRouter.cs", ["Server.MailboxRoutingTests", "Server.MailboxRouterTests"]),
    ("SMTP.envelope_bcc", "SMTP", "Envelope recipients (BCC) kept apart from headers", "Server/MessageConverter.cs", ["Acl.RecipientVisibility", "Acl.MessageConverterAcl"]),
    ("SMTP.recipient_limit", "SMTP", "Recipient limit per transaction", "smtpserver (RecipientLimit)", ["SecurityAudit.SmtpLimits"]),
    ("SMTP.unicode", "SMTP", "Polish characters and Unicode in subject and bodies", "Server/MimeProcessingService.cs", ["Tests.EncodingProvider"]),
    ("SMTP.long_subject", "SMTP", "Very long subjects", "Server/MessageConverter.cs", []),
    ("SMTP.attachments", "SMTP", "Attachments stored byte-exact", "ApiModel/Message.cs", []),
    ("SMTP.large_message", "SMTP", "Large messages (15 MB)", "smtpserver DataVerb", []),
    ("SMTP.message_size_limit", "SMTP", "Message size limit (SIZE / MaxMessageSize)", "ServerOptions.MaxMessageSize", ["SecurityAudit.SmtpSizeParameter", "SecurityAudit.SmtpLimits"]),
    ("SMTP.aborted_connections", "SMTP", "Aborted / partial transfers leave no message", "smtpserver Connection", []),
    ("SMTP.reconnect", "SMTP", "Repeated sessions", "smtpserver", []),
    ("SMTP.concurrent", "SMTP", "Concurrent deliveries without loss or duplicates", "Server/TaskQueue.cs", []),
    ("SMTP.connection_limit_per_client", "SMTP", "Per-client connection limit (421)", "ServerOptions.MaxConnectionsPerClient", ["SecurityAudit.SmtpLimits"]),
    ("SMTP.eml_roundtrip", "SMTP", "Stored source equals the sent source", "Controllers/MessagesController.cs", []),
    ("SMTP.durability_ack", "SMTP", "250 OK only after the message is stored", "smtpserver/Verbs/DataVerb.cs", []),
    ("SMTP.extra_listener", "SMTP", "Additional SMTP listeners", "Server/Listeners", ["Listeners.SmtpListenerIntegration", "Listeners.ListenerManager"]),
    ("SMTP.auth", "SMTP", "SMTP AUTH (PLAIN/LOGIN/CRAM-MD5/XOAUTH2)", "Server/SmtpAuth", ["Server.SmtpAuthAccount", "Identity.MailPasskeyOAuth2", "Auth.OAuth2TokenValidator"]),
    ("SMTP.tls", "SMTP", "STARTTLS / implicit TLS for SMTP", "Server/Tls, SSCertGenerator.cs", ["Tls.", "SSCertGenerator", "CertificateHelper"]),
    ("SMTP.validation_expressions", "SMTP", "Recipient / message / command validation expressions", "Server/ScriptingHost.cs", ["Server.ScriptingHost"]),
    ("SMTP.session_log", "SMTP", "SMTP session recording", "Controllers/SessionsController.cs", []),
    # ---- other protocols ---------------------------------------------------------------------------------------
    ("IMAP.login_list_fetch", "IMAP", "IMAP login, list, select, search, fetch", "Server/ImapServer.cs, Server/Imap", ["Acl.ImapAcl", "Tests.ImapSearch", "Tests.ImapFolderNames", "Tests.ImapUid", "Listeners.ImapPop3"]),
    ("IMAP.bad_credentials", "IMAP", "IMAP rejects bad credentials", "Server/Imap/SessionHandler.cs", ["Acl.ImapAnonymousAccess"]),
    ("IMAP.secure_required_default", "IMAP", "IMAP refuses plaintext login when TLS is offered", "Server/Imap/SessionHandler.cs", ["Listeners.ImapDefaultListenerTls"]),
    ("IMAP.starttls", "IMAP", "IMAP STARTTLS", "Server/ImapServer.cs", ["Listeners.ImapDefaultListenerTls"]),
    ("POP3.login_list_retr_dele", "POP3", "POP3 login, STAT, LIST, RETR, UIDL, DELE", "Server/Pop3Server.cs", ["Pop3.", "Acl.Pop3Acl"]),
    ("POP3.bad_credentials", "POP3", "POP3 rejects bad credentials", "Server/Pop3", ["Acl.Pop3AclAnonymous", "Pop3.CommandHandlers"]),
    ("POP3.secure_required_default", "POP3", "POP3 refuses USER/PASS before STLS", "Server/Pop3/Pop3Security.cs", ["Acl.Pop3AclSecureConnection"]),
    ("POP3.stls", "POP3", "POP3 STLS", "Server/Pop3Server.cs", ["Acl.Pop3AclSecureConnection"]),
    # ---- relay / sending ---------------------------------------------------------------------------------------
    ("RELAY.default_deny", "Relay", "No relay rule means nothing leaves", "Server/Relay", ["Relay.RelayRuleEngine", "Relay.ExternalRelay"]),
    ("RELAY.upstream_down", "Relay", "Upstream relay server unavailable", "Server/Relay", []),
    ("RELAY.rules_engine", "Relay", "Relay rule conditions and actions", "Server/Relay/RelayRuleEngine.cs", ["Relay.RelayRuleEngine", "Relay.RelayExpression", "Relay.RelayRuleAdministration"]),
    ("MAILRULE.apply_on_delivery", "Mail rules", "User mail rules applied to new mail", "Server/MailRules", ["Acl.UserMailRule", "MailRules."]),
    # ---- access control ----------------------------------------------------------------------------------------
    ("ACL.user_scope", "Access control", "A User sees only messages matching the admin rules", "Server/Acl, Server/MailAccess", ["Acl.MessageAccess", "Acl.CrossChannelAclMatrix", "Acl.MessageSearchAcl", "Acl.AccessExpression", "Acl.AccessRule"]),
    ("ACL.groups_and_objects", "Access control", "User groups, object groups, expressions", "Server/Acl", ["Identity.UserGroup", "Acl.AclObjectGroup", "Acl.GroupAccessRules"]),
    ("ACL.shares_and_transfer", "Access control", "Message sharing and transfer", "Controllers/MessageSharesController.cs", ["Acl.MessageShare", "Acl.MessageTransfer"]),
    ("ACL.read_state_and_folders", "Access control", "Per-user read state and folders", "Server/MailAccess", ["Acl.UserFolder", "Acl.UserReadState"]),
    ("ACL.migrations", "Access control", "Database migrations keep data", "Migrations", ["DBMigrations.", "Acl.MessageAclMigration", "Acl.UpgradeCompatibility", "Acl.GroupAccessRulesMigration"]),
    # ---- accounts ----------------------------------------------------------------------------------------------
    ("AUTH.accounts_passwords", "Accounts", "Local accounts, password policy, lockout", "Server/Identity", ["Identity.AccountService", "Identity.PasswordPolicy", "Identity.AppPasswordHasher", "Identity.UserAdministration", "Identity.WebSession", "Identity.WebAuthorization"]),
    ("AUTH.bootstrap_setup", "Accounts", "First administrator (setup page, CLI, recovery)", "Controllers/SetupController.cs", ["Identity.Setup", "Identity.AdminBootstrap", "Identity.AdminRecovery", "Identity.BootstrapToken"]),
    ("AUTH.passkeys", "Accounts", "Passkeys (WebAuthn)", "Controllers/PasskeysController.cs", ["Identity.Passkey"]),
    ("AUTH.entra", "Accounts", "Microsoft Entra ID sign-in", "Server/Entra", ["Acl.EntraLogin"]),
    ("AUTH.api_tokens", "Accounts", "API tokens and external API gate", "Server/Identity/ApiToken*", ["Identity.ApiToken", "Identity.ExternalApiAccess"]),
    # ---- exports -----------------------------------------------------------------------------------------------
    ("EXPORT.csv", "Export", "CSV export", "Server/Export", ["Acl.Export"]),
    ("EXPORT.xlsx", "Export", "XLSX export", "Server/Export", ["Acl.Export"]),
    ("EXPORT.eml", "Export", "EML export", "Server/Export", ["Acl.Export"]),
    ("EXPORT.msg", "Export", "MSG export", "Server/Export", ["Acl.Export"]),
    ("EXPORT.pdf", "Export", "PDF export", "Server/Export/Pdf", ["Acl.ExportPdf"]),
    ("EXPORT.pst", "Export", "PST export", "Server/Export/Pst", ["Acl.ExportPst"]),
    ("EXPORT.modes", "Export", "Scopes: selected, folders, search, all, date range", "Server/Export", ["Acl.Export"]),
    ("EXPORT.validation", "Export", "Export validation, cancel, delete, history", "Controllers/ExportsController.cs", ["Acl.Export"]),
    ("EXPORT.permissions", "Export", "EXPORT_* permissions", "Controllers/AdminExportPermissionsController.cs", ["Acl.Export"]),
    ("EXPORT.user_cannot_export_others", "Export", "A User cannot export mail outside the scope or another user's job", "Server/Export", ["Acl.Export"]),
    # ---- operations --------------------------------------------------------------------------------------------
    ("PERSIST.restart", "Operations", "Data survives restart", "Data/FakeSmtpDbContext.cs", ["DBMigrations."]),
    ("RECOVERY.kill9", "Operations", "Recovery after kill -9", "Program.cs", []),
    ("RECOVERY.smtp_interrupted_transfer", "Operations", "Interrupted SMTP transfer", "smtpserver", []),
    ("RECOVERY.database_locked", "Operations", "Database locked for a while", "Data", []),
    ("RECOVERY.database_replaced", "Operations", "Database removed / restored between restarts", "Data", []),
    ("RECOVERY.corrupt_database", "Operations", "Corrupt database is reported, not replaced", "Program.cs", []),
    ("RETENTION.message_retention", "Operations", "Message / audit retention and trimming", "Server/Retention", ["Audit.RetentionRunner"]),
    ("TASKS.export_jobs", "Operations", "Background export jobs", "Server/Export", ["Acl.Export"]),
    ("CLI.options", "Operations", "Command-line options and environment variables", "CommandLineParser.cs", ["CommandLine.", "Tests.DirectoryHelper"]),
    ("HTML.sanitizer", "Message view", "HTML sanitising for the message view", "Server/Html", ["Html.MessageHtmlSanitizer", "Controllers.MessageHtmlSecurity"]),
    ("NOTIFY.signalr", "Message view", "SignalR notifications per user", "Hubs/NotificationsHub.cs", ["SecurityGaps.SignalR"]),
    ("API.sweep.anonymous", "API", "Every operation refuses anonymous calls unless public", "all controllers", []),
    ("API.sweep.admin_robustness", "API", "Every operation survives garbage input (no 5xx)", "all controllers", []),
    ("PERF.list_scaling", "Performance", "List latency independent of mailbox size", "Controllers/MessagesController.cs", []),
    # ---- web panel ---------------------------------------------------------------------------------------------
    ("UI.login_logout", "Web panel", "Login and logout", "ClientApp/src/components/login.vue", []),
    ("UI.login_errors", "Web panel", "Login error messages", "login.vue", []),
    ("UI.navigation", "Web panel", "All panel routes (21)", "ClientApp/src/router.ts", []),
    ("UI.message_list", "Web panel", "Message list", "messagelist.vue", []),
    ("UI.open_message", "Web panel", "Open a message", "messageview.vue", []),
    ("UI.message_tabs", "Web panel", "Message view tabs", "messageview.vue", []),
    ("UI.search", "Web panel", "Search box", "messagelist.vue", []),
    ("UI.filters_panel", "Web panel", "Filters panel", "messagelist.vue", []),
    ("UI.sort", "Web panel", "Sorting", "messagelist.vue", []),
    ("UI.paging", "Web panel", "Paging and page size", "messagelist.vue", []),
    ("UI.attachments_download", "Web panel", "Attachment download", "messageviewattachments.vue", []),
    ("UI.read_state", "Web panel", "Mark read / unread", "messagelist.vue", []),
    ("UI.delete_message", "Web panel", "Delete messages", "messagelist.vue", []),
    ("UI.export_wizard", "Web panel", "Export wizard (opens)", "exportwizard.vue", []),
    ("UI.settings_dialog", "Web panel", "Settings dialog", "settingsdialog.vue", []),
    ("UI.theme_toggle", "Web panel", "Light / dark toggle", "appdark.ts", []),
    ("UI.responsive", "Web panel", "Responsive layout (360-1920 px)", "css", []),
    ("UI.user_role_view", "Web panel", "Role User view / forced password change", "router.ts", []),
    ("UI.api_browser_wiki", "Web panel", "API browser and wiki pages (pages render without errors)", "components/apibrowser.vue, wiki.vue", []),
    # ---- not runnable in the Linux sandbox ----------------------------------------------------------------------
    ("WIN.service_msi", "Windows", "Windows service and MSI installer", "deploy/windows", []),
    ("WIN.desktop_app", "Windows", "Desktop application (tray)", "Huherko.FakeSmtp.Desktop", []),
]

# bugs found and fixed in this stage (also listed in the report)
BUGS = [
    {"id": "QA-001", "status": "FIXED", "area": "API", "title": "GET /api/Messages/{id}/raw returned mojibake for 8-bit UTF-8 multipart messages",
     "cause": "multipart bodies have no charset, so the source was decoded with the session encoding (Latin-1) instead of UTF-8",
     "fix": "ApiModel.Message.DecodeSourceText: valid UTF-8 is read as UTF-8, otherwise the old behaviour", "tests": ["tests/test_regressions.py::test_qa001_*"]},
    {"id": "QA-002", "status": "FIXED", "area": "SMTP", "title": "250 Mail accepted was sent before the message was stored (acknowledged mail lost on crash or storage failure)",
     "cause": "DataVerb wrote the 250 reply and only then called CommitMessage; reproduced 10 of 10 times with kill -9 right after the reply",
     "fix": "CommitMessage now runs before the 250 reply; a storage failure no longer yields 250", "tests": ["tests/test_recovery.py::test_qa002_*", "DataVerbTests.Data_CommitsMessageBeforeAcknowledging", "DataVerbTests.Data_CommitFailure_IsNotAcknowledged"]},
    {"id": "QA-003", "status": "FIXED", "area": "Performance", "title": "Message list loaded the whole mailbox into memory for every request (page of 50 cost O(mailbox))",
     "cause": "GetSummaries called AsEnumerable() before paging; 25,000 messages took 450 ms for one page",
     "fix": "COUNT and OFFSET/LIMIT in SQL, per-row mapping only for the page (QueryableExtensions.GetPaged)", "tests": ["tests/test_scale_regression.py"]},
    {"id": "QA-004", "status": "FIXED", "area": "Web panel", "title": "Toolbar Delete button always failed with \"t.map is not a function\"",
     "cause": "v-on:click=\"trashSelected\" passed the MouseEvent as the optional target-list argument",
     "fix": "handler called with parentheses and the argument checked with Array.isArray", "tests": ["tests/test_ui.py::test_delete_selected_message"]},
]

OBSERVATIONS = [
    {"id": "QA-O1", "title": "The stored message source lacks the final line break before the DATA terminator (harmless for MIME readers); not changed."},
    {"id": "QA-O2", "title": "SMTP delivery throughput is about 240 messages/s regardless of connection count: storage is serialised by a single worker queue (by design); not changed."},
    {"id": "QA-O3", "title": "There is no database index on Messages.ReceivedDate; list latency still grows with mailbox size (about 75 ms at 12,500 messages, 450 ms before QA-003 was fixed). An index needs a migration, left as a recommendation (a later stage)."},
    {"id": "QA-O4", "title": "PUT /api/admin/branding/name silently resets the name when the body has an unknown property name (null InstanceName means reset)."},
    {"id": "QA-O5", "title": "The Messages/Sessions tabs keep their hidden tables in the DOM; selectors must be scoped to the active pane (test-only note)."},
    {"id": "QA-O6", "title": "Plain-text IMAP/POP3 login is refused only when the listener can offer TLS; a listener with TLS mode None accepts it and logs a warning (by design)."},
]
