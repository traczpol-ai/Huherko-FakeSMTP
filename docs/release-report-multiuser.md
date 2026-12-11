# Multi-user release report (stages 1–12)

Covers everything built since release fork-v1.0.1 (base commit `553b78c`). Status wording is strict: "done" means implemented and exercised by automated tests that passed in CI; "not verified" means no automated or manual evidence exists in this environment.

## 1. Fixed bugs

- 1.1 "Mark as read" affected all messages: now acts on the selected ids only, with a separate "mark all" action; the read state is per user (ADR-058). Server checks scope for every id.
- 1.2 Certificate installation: private-key lookup error FAKESMTP-25023 fixed in the installer scripts, certificate validation warnings (name, chain, validity), panel HTTPS and HTTP→HTTPS redirect switches with rollback (ADR-047, ADR-052).
- 1.3 Logo opens the home page of the current instance.
- 1.4 Changing the administrator login is stored in the database, the old login stops working and permissions follow the account id.
- 2 "Report a problem" menu item opens the GitHub issues page in a new tab.
- POP3 DELE no longer removes messages for other users (per-user view, ADR-059).

## 2. Implemented features

User groups and group permissions (ADR-053); ACL object groups, group-based access rules and the AND/OR/parentheses expression engine with graphical and manual editors and a rule tester (ADR-054..056); relay rules on the same expression engine with priorities and decision logging (ADR-057, ADR-048); per-user folders, read state, flags, categories and two-step delete, plus a separate global-delete permission with confirmation and audit (ADR-058); IMAP and POP3 on the per-user model (ADR-059); per-user mail rules and the message context menu with "create rule from message" (ADR-060); EML/MSG import with access grants and EML/MSG export of one or many messages (ADR-061); REST API for browsing messages with OpenAPI, attachments list, per-user unread filter and API-token access (ADR-062, docs/api-messages.md); Microsoft Entra ID sign-in (ADR-063, docs/entra-id.md); audit of logins, login/permission/group/ACL/relay changes, imports, global deletes and certificate changes.

## 3. Modified files (88)

- `.github/workflows/fork-windows-package.yml`
- `Huherko.FakeSmtp.Tests/Acl/ImapAclTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/MessageAccessControllerTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/MessageSearchAclTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/Pop3AclTests.cs`
- `Huherko.FakeSmtp.Tests/Audit/AuditLogTests.cs`
- `Huherko.FakeSmtp.Tests/Controllers/BulkMessageOperationsTests.cs`
- `Huherko.FakeSmtp.Tests/Identity/ApiTokenTests.cs`
- `Huherko.FakeSmtp.Tests/Identity/UserAdministrationServiceTests.cs`
- `Huherko.FakeSmtp.Tests/Identity/WebAuthorizationTests.cs`
- `Huherko.FakeSmtp.Tests/Server/Tls/ManagedTlsCertificateServiceTests.cs`
- `Huherko.FakeSmtp.Tests/TestHelpers/AclWorld.cs`
- `Huherko.FakeSmtp.Tests/TestHelpers/TestMessagesRepository.cs`
- `Huherko.FakeSmtp.Tests/TestMessagesRepository.cs`
- `Huherko.FakeSmtp/ApiModel/BulkMessageOperations.cs`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/AccessRulesController.ts`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/AdminUsersController.ts`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/MessagesController.ts`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/RelayRulesController.ts`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/TlsCertificateController.ts`
- `Huherko.FakeSmtp/ClientApp/src/components/home/home.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/login.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/messagelist.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/messageview.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/relayrules.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/tlscertificate.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/useraccessrules.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/useradmin.vue`
- `Huherko.FakeSmtp/ClientApp/src/css/site.css`
- `Huherko.FakeSmtp/ClientApp/src/icons.ts`
- `Huherko.FakeSmtp/Controllers/AccountController.cs`
- `Huherko.FakeSmtp/Controllers/AdminAccessRulesController.cs`
- `Huherko.FakeSmtp/Controllers/AdminTlsCertificateController.cs`
- `Huherko.FakeSmtp/Controllers/AdminUsersController.cs`
- `Huherko.FakeSmtp/Controllers/MessagesController.cs`
- `Huherko.FakeSmtp/Data/AccessRuleModelConfiguration.cs`
- `Huherko.FakeSmtp/Data/FakeSmtpDbContext.cs`
- `Huherko.FakeSmtp/Data/IMessagesRepository.cs`
- `Huherko.FakeSmtp/Data/MessagesRepository.cs`
- `Huherko.FakeSmtp/Data/RelayRuleModelConfiguration.cs`
- `Huherko.FakeSmtp/DbModel/AccessRule.cs`
- `Huherko.FakeSmtp/DbModel/AppUser.cs`
- `Huherko.FakeSmtp/DbModel/Message.cs`
- `Huherko.FakeSmtp/DbModel/MessageRecipient.cs`
- `Huherko.FakeSmtp/DbModel/RelayRule.cs`
- `Huherko.FakeSmtp/Huherko.FakeSmtp.csproj`
- `Huherko.FakeSmtp/Migrations/FakeSmtpDbContextModelSnapshot.cs`
- `Huherko.FakeSmtp/Program.cs`
- `Huherko.FakeSmtp/Server/Acl/AccessPrincipal.cs`
- `Huherko.FakeSmtp/Server/Acl/AccessRuleAdministrationService.cs`
- `Huherko.FakeSmtp/Server/Acl/AccessRuleValueNormalizer.cs`
- `Huherko.FakeSmtp/Server/Acl/MessageAccessService.cs`
- `Huherko.FakeSmtp/Server/Audit/AuditEntry.cs`
- `Huherko.FakeSmtp/Server/FakeSmtpServer.cs`
- `Huherko.FakeSmtp/Server/Identity/AccountService.cs`
- `Huherko.FakeSmtp/Server/Identity/ApiTokenService.cs`
- `Huherko.FakeSmtp/Server/Identity/AppAuthentication.cs`
- `Huherko.FakeSmtp/Server/Identity/UserAdministrationService.cs`
- `Huherko.FakeSmtp/Server/Imap/ImapSearchTranslator.cs`
- `Huherko.FakeSmtp/Server/Imap/SessionHandler.cs`
- `Huherko.FakeSmtp/Server/MailAccess/MailAccess.cs`
- `Huherko.FakeSmtp/Server/Pop3/CommandHandlers/DeleCommand.cs`
- `Huherko.FakeSmtp/Server/Pop3/CommandHandlers/QuitCommand.cs`
- `Huherko.FakeSmtp/Server/Relay/RelayRuleAdministrationService.cs`
- `Huherko.FakeSmtp/Server/Relay/RelayRuleEngine.cs`
- `Huherko.FakeSmtp/Server/Relay/RelayRuleProvider.cs`
- `Huherko.FakeSmtp/Server/Search/MessageSearchQuery.cs`
- `Huherko.FakeSmtp/Server/Settings/ServerOptions.cs`
- `Huherko.FakeSmtp/Server/Settings/ServerOptionsSource.cs`
- `Huherko.FakeSmtp/Server/Tls/ManagedTlsCertificateService.cs`
- `Huherko.FakeSmtp/Server/Tls/TlsCertificateModels.cs`
- `Huherko.FakeSmtp/Startup.cs`
- `deploy/windows/FakeSmtpDeployment.psm1`
- `deploy/windows/install-service.ps1`
- `deploy/windows/msi/CustomActions.Tests/InstallerConfigTests.cs`
- `deploy/windows/msi/CustomActions/InstallerConfig.cs`
- `deploy/windows/msi/Package.wxs`
- `deploy/windows/msi/Ui.wxs`
- `deploy/windows/msi/tests/Invoke-MsiSmokeTest.ps1`
- `deploy/windows/tests/FakeSmtpDeployment.Tests.ps1`
- `deploy/windows/verify-installation.ps1`
- `docs/README.md`
- `docs/customization/ARCHITECTURE-DECISIONS.md`
- `docs/msi-installer.md`
- `docs/relay.md`
- `docs/roles-and-acl.md`
- `docs/tls-certificate.md`
- `docs/windows-deployment.md`

## 4. New files (78)

- `Huherko.FakeSmtp.Tests/Acl/AccessExpressionIntegrationTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/AccessExpressionTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/AclObjectGroupTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/EntraLoginTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/GroupAccessRulesTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/MessageApiTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/MessageTransferTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/UserFolderTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/UserMailRuleTests.cs`
- `Huherko.FakeSmtp.Tests/Acl/UserReadStateTests.cs`
- `Huherko.FakeSmtp.Tests/Identity/UserGroupTests.cs`
- `Huherko.FakeSmtp.Tests/Relay/RelayExpressionTests.cs`
- `Huherko.FakeSmtp.Tests/Server/Tls/WebHttpsRedirectTests.cs`
- `Huherko.FakeSmtp/ApiModel/MessageAttachment.cs`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/AdminAclObjectsController.ts`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/AdminUserGroupsController.ts`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/EntraController.ts`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/MailFoldersController.ts`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/MailRulesController.ts`
- `Huherko.FakeSmtp/ClientApp/src/ApiClient/MessageTransferController.ts`
- `Huherko.FakeSmtp/ClientApp/src/components/accessexpression.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/aclobjects.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/entrasettings.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/mailfolders.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/mailrules.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/messageimport.vue`
- `Huherko.FakeSmtp/ClientApp/src/components/usergroups.vue`
- `Huherko.FakeSmtp/Controllers/AdminAccessExpressionsController.cs`
- `Huherko.FakeSmtp/Controllers/AdminAclObjectsController.cs`
- `Huherko.FakeSmtp/Controllers/AdminEntraController.cs`
- `Huherko.FakeSmtp/Controllers/AdminUserGroupsController.cs`
- `Huherko.FakeSmtp/Controllers/EntraAuthController.cs`
- `Huherko.FakeSmtp/Controllers/MailFoldersController.cs`
- `Huherko.FakeSmtp/Controllers/MailRulesController.cs`
- `Huherko.FakeSmtp/Controllers/MessageTransferController.cs`
- `Huherko.FakeSmtp/Data/AclObjectModelConfiguration.cs`
- `Huherko.FakeSmtp/Data/EntraModelConfiguration.cs`
- `Huherko.FakeSmtp/Data/UserGroupModelConfiguration.cs`
- `Huherko.FakeSmtp/Data/UserMailStateModelConfiguration.cs`
- `Huherko.FakeSmtp/Data/UserReadState.cs`
- `Huherko.FakeSmtp/DbModel/AclObjectGroup.cs`
- `Huherko.FakeSmtp/DbModel/EntraSettings.cs`
- `Huherko.FakeSmtp/DbModel/MessageAccessGrant.cs`
- `Huherko.FakeSmtp/DbModel/UserExternalIdentity.cs`
- `Huherko.FakeSmtp/DbModel/UserGroup.cs`
- `Huherko.FakeSmtp/DbModel/UserMailRule.cs`
- `Huherko.FakeSmtp/DbModel/UserMailState.cs`
- `Huherko.FakeSmtp/Migrations/20261211120000_AddUserGroups.cs`
- `Huherko.FakeSmtp/Migrations/20261211150000_AddAclObjectGroups.cs`
- `Huherko.FakeSmtp/Migrations/20261211160000_AddGroupAccessRules.cs`
- `Huherko.FakeSmtp/Migrations/20261211170000_AddRelayConditionExpression.cs`
- `Huherko.FakeSmtp/Migrations/20261211180000_AddUserMailState.cs`
- `Huherko.FakeSmtp/Migrations/20261211190000_AddUserMailRules.cs`
- `Huherko.FakeSmtp/Migrations/20261211200000_AddMessageAccessGrants.cs`
- `Huherko.FakeSmtp/Migrations/20261211210000_AddEntraLogin.cs`
- `Huherko.FakeSmtp/Server/Acl/AccessExpression.cs`
- `Huherko.FakeSmtp/Server/Acl/AccessExpressionConverter.cs`
- `Huherko.FakeSmtp/Server/Acl/AccessExpressionTester.cs`
- `Huherko.FakeSmtp/Server/Acl/AclObjectAdministrationService.cs`
- `Huherko.FakeSmtp/Server/Acl/AclObjects.cs`
- `Huherko.FakeSmtp/Server/Acl/ExpressionCore.cs`
- `Huherko.FakeSmtp/Server/Entra/EntraModel.cs`
- `Huherko.FakeSmtp/Server/Entra/EntraOidcClient.cs`
- `Huherko.FakeSmtp/Server/Entra/EntraSignInService.cs`
- `Huherko.FakeSmtp/Server/Identity/UserGroupAdministrationService.cs`
- `Huherko.FakeSmtp/Server/Identity/UserGroupPermissions.cs`
- `Huherko.FakeSmtp/Server/Mail/UserFolderResolver.cs`
- `Huherko.FakeSmtp/Server/Mail/UserFolderService.cs`
- `Huherko.FakeSmtp/Server/MailRules/MailRuleModel.cs`
- `Huherko.FakeSmtp/Server/MailRules/UserMailRuleService.cs`
- `Huherko.FakeSmtp/Server/Relay/RelayExpression.cs`
- `Huherko.FakeSmtp/Server/Tls/WebHttpsCertificateProvider.cs`
- `Huherko.FakeSmtp/Server/Tls/WebHttpsRedirect.cs`
- `Huherko.FakeSmtp/Server/Transfer/MessageExportService.cs`
- `Huherko.FakeSmtp/Server/Transfer/MessageImportService.cs`
- `Huherko.FakeSmtp/Server/Transfer/MsgConverter.cs`
- `docs/api-messages.md`
- `docs/entra-id.md`

## 5. Database migrations

All migrations are additive (new tables and columns with defaults); no table or data is dropped on the way up. Every migration has a `Down` that drops only what it created.

| Migration | Adds |
| --- | --- |
| `20261211120000_AddUserGroups` | user groups, members, group permissions |
| `20261211150000_AddAclObjectGroups` | ACL object groups and items |
| `20261211160000_AddGroupAccessRules` | group-owned access rules |
| `20261211170000_AddRelayConditionExpression` | relay expression column |
| `20261211180000_AddUserMailState` | per-user folders, message states and folder placements |
| `20261211190000_AddUserMailRules` | per-user mail rules |
| `20261211200000_AddMessageAccessGrants` | access grants (import and sharing) |
| `20261211210000_AddEntraLogin` | Entra settings and user identity links |

Rollback: restore the database backup taken before the upgrade, or migrate down with EF to `20261206193015_AddRelayRules`. Rolling back loses data stored in the dropped tables (per-user states and folders, mail rules, grants, links) but never messages; this is covered by `UpgradeCompatibilityTests`.

## 6. Configuration changes

- `ServerOptions:WebHttps` and `ServerOptions:WebHttpsRedirect` (default off) for the panel HTTPS (ADR-052).
- `Entra:ClientSecret` (environment variable `Entra__ClientSecret`), optional, only for confidential-client setups.
- Legacy `AutomaticEmails`/`AutomaticRelayExpression` are ignored with a startup warning; relay is driven only by relay rules.
- Existing configuration files keep working.

## 7. Test results

CI run on commit `8fd3d94` (all jobs green, no compiler or workflow warnings): 1376 unit tests passed, 0 failed, 0 skipped, plus PowerShell analysis, WiX build, win-x64 build, smoke test, MSI build and the Windows MSI install/upgrade test. Stage 12 added `UpgradeCompatibilityTests` (migration of a pre-multi-user database and rollback).

Requirement tests 1–28 and where they live:

| # | Requirement | Test class |
| --- | --- | --- |
| 1, 2 | mark selected / mark all read | `BulkMessageOperationsTests`, `UserReadStateTests` |
| 3 | certificate installation | `ManagedTlsCertificateServiceTests`, `AdminTlsCertificateControllerTests` |
| 4 | HTTP→HTTPS redirect | `WebHttpsRedirectTests` |
| 5 | administrator login change | `UserAdministrationServiceTests` |
| 6 | ACL groups | `AclObjectGroupTests`, `GroupAccessRulesTests` |
| 7, 8 | AND/OR and parentheses | `AccessExpressionTests`, `AccessExpressionIntegrationTests`, `RelayExpressionTests` |
| 9, 10 | relay policies and priorities | `RelayRuleEngineTests`, `RelayRuleAdministrationServiceTests` |
| 11, 12 | user groups and group permissions | `UserGroupTests` |
| 13 | individual folders | `UserFolderTests` |
| 14, 15 | individual and global delete | `UserFolderTests`, `UserReadStateTests`, `BulkMessageOperationsTests` |
| 16 | IMAP | `ImapAclTests` |
| 17 | POP3 | `Pop3AclTests`, `Pop3AclDeleteEnabledTests` |
| 18 | mail rules | `UserMailRuleTests` |
| 19 | context menu | **no automated test**: UI built with `vite build` and linted only |
| 20–23 | EML/MSG import and export | `MessageTransferTests` |
| 24 | API authorization | `MessageApiTests`, `MessageAccessControllerTests`, `ApiTokenTests`, `WebAuthorizationTests` |
| 25 | Entra ID | `EntraLoginTests` (fake identity provider) |
| 26 | local login | `AccountServiceTests`, `EntraLoginTests` (policy) |
| 27 | migration of existing data | `UpgradeCompatibilityTests`, `MessageAclMigrationTests` |
| 28 | isolation between users | `UserFolderTests.AliceMoves_ReadsAndDeletes_BobKeepsEverything`, `CrossChannelAclMatrixTests` |

The special A/B test (A marks read, moves and deletes; B keeps access, read state and location) passes.

## 8. Not solved or not verified

- No test against real Microsoft Entra ID (no tenant): only linking logic, state/PKCE handling and the controller flow with a fake provider. SAML, FIDO2 and Windows Hello are not implemented separately; they are available only through Entra ID's own sign-in.
- Generated `.msg` files were verified by reading them back with MsgReader, not by opening them in Outlook.
- Real IMAP/POP3 mail clients (Outlook, Thunderbird) were not used; the protocol servers are tested with library clients.
- The web UI (context menu, rule editor, Entra tab, import dialog) was built and linted but not clicked through in a browser; there is no automated UI test in CI (item 19).
- A password login blocked by the Entra "disable password sign-in" policy is audited as a successful login followed by a denied one.
- Installer and certificate flows on a real Windows machine were exercised only by the CI MSI test.
- Not yet implemented from the follow-up queue: PST/PDF/CSV/XLSX export, API Browser and local Wiki.

## 9. Upgrading an existing installation

1. Back up the data directory (SQLite database) and `appsettings`.
2. Install the new MSI over the old one (or replace the self-contained build). Migrations run automatically on first start.
3. Sign in as an administrator, open **Users** and review the group permissions; old per-user permission flags keep working next to groups.
4. Optional: configure the panel HTTPS certificate, relay rules and Entra ID.

## 10. Administrator actions

- Required: none for the service to start.
- Recommended: review ACL rules and per-user permissions (the "may delete from the server" permission is separate from individual delete); define relay rules (without rules nothing is relayed); link users in the **Entra ID** tab and register the redirect URI `https://<server>/api/account/entra/callback` in the Entra app registration before enabling it.
