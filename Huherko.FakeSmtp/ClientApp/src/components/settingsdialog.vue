<template>
    <el-dialog title="Settings" :visible="visible" width="min(96vw, max(80vw, 720px))" class="settings-dialog" top="4vh" :close-on-click-modal="false" @open="refresh" :before-close="handleClose">
        <div v-loading="loading">
            <el-alert v-if="error" type="error" title="Error" show-icon>
                {{error.message}}
            </el-alert>

            <el-form v-if="server" :model="this" ref="form" :rules="rules" :disabled="saving" scroll-to-error>
                <div class="settings-layout">
                <!-- ADR-080: grouped vertical navigation (wide screens) or a grouped select (narrow screens). -->
                <nav class="settings-nav" aria-label="Settings sections">
                    <div v-for="group in visibleNavGroups" :key="group.id" class="settings-nav-group">
                        <div class="settings-nav-heading">{{ group.label }}</div>
                        <button v-for="t in group.tabs" :key="t" type="button" class="settings-nav-item"
                                :class="{ active: activeTab === t }" :data-tab="t" @click="selectTab(t)">{{ settingsTabLabels[t] }}</button>
                    </div>
                </nav>
                <el-select class="settings-nav-select" :model-value="activeTab" @change="selectTab" aria-label="Settings section">
                    <el-option-group v-for="group in visibleNavGroups" :key="group.id" :label="group.label">
                        <el-option v-for="t in group.tabs" :key="t" :label="settingsTabLabels[t]" :value="t" />
                    </el-option-group>
                </el-select>
                <el-tabs class="settings-tabs" tab-position="top" v-model="activeTab" @tab-change="onTabChange">
                    <el-tab-pane label="General" name="general">
                        <el-form-item label="Hostname (SMTP, IMAP, POP3)" prop="server.hostName">
                            <el-input v-model="server.hostName" :disabled="server.lockedSettings.hostName">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.hostName" :title="`Locked: ${server.lockedSettings.hostName}`"><Lock /></el-icon>
                                </template>
                            </el-input>
                        </el-form-item>


                        <el-form-item label="Allow Remote Connections (SMTP, IMAP, POP3)" prop="server.allowRemoteConnections">

                            <el-icon v-if="server.lockedSettings.allowRemoteConnections" :title="`Locked: ${server.lockedSettings.allowRemoteConnections}`"><Lock /></el-icon>

                            <el-switch v-model="server.allowRemoteConnections" :disabled="server.lockedSettings.allowRemoteConnections">
                            </el-switch>

                        </el-form-item>

                        <el-form-item label="Bind Address (SMTP, IMAP, POP3)" prop="server.bindAddress">
                            <el-input v-model="server.bindAddress" :disabled="server.lockedSettings.bindAddress" placeholder="Leave empty to use default (0.0.0.0 when remote connections allowed, 127.0.0.1 when not)">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.bindAddress" :title="`Locked: ${server.lockedSettings.bindAddress}`"><Lock /></el-icon>
                                </template>
                            </el-input>
                        </el-form-item>

                        <el-form-item label="Max message size in MB (SMTP, 0 = no limit)" prop="server.maxMessageSize">
                            <el-input-number id="max-message-size-mb" :min="0" :max="2048" :step="1" controls-position="right" v-model="maxMessageSizeMb" :disabled="server.lockedSettings.maxMessageSize">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.maxMessageSize" :title="`Locked: ${server.lockedSettings.maxMessageSize}`"><Lock /></el-icon>
                                </template>
                            </el-input-number>
                        </el-form-item>

                        <el-form-item label="Disable IPv6 (SMTP, IMAP, POP3)" prop="server.disableIPv6">
                            <el-icon v-if="server.lockedSettings.disableIPv6" :title="`Locked: ${server.lockedSettings.disableIPv6}`"><Lock /></el-icon>

                            <el-switch v-model="server.disableIPv6" :disabled="server.lockedSettings.disableIPv6" />
                        </el-form-item>

                        <el-form-item label="Require Authentication (SMTP, IMAP, POP3)" prop="server.authenticationRequired">
                            <el-icon v-if="server.lockedSettings.authenticationRequired" :title="`Locked: ${server.lockedSettings.authenticationRequired}`"><Lock /></el-icon>

                            <el-switch v-model="server.authenticationRequired" :disabled="server.lockedSettings.authenticationRequired" />
                        </el-form-item>

                        <el-form-item label="# of Messages to Keep per mailbox (0 = no limit)" prop="server.numberOfMessagesToKeep">
                            <el-icon v-if="server.lockedSettings.numberOfMessagesToKeep" :title="`Locked: ${server.lockedSettings.numberOfMessagesToKeep}`"><Lock /></el-icon>

                            <el-input-number id="messages-to-keep" :min=0 controls-position="right" v-model="server.numberOfMessagesToKeep" :disabled="server.lockedSettings.numberOfMessagesToKeep">
                            </el-input-number>
                        </el-form-item>

                        <el-form-item label="# of Sessions to Keep" prop="server.numberOfSessionsToKeep">
                            <el-icon v-if="server.lockedSettings.numberOfSessionsToKeep" :title="`Locked: ${server.lockedSettings.numberOfSessionsToKeep}`"><Lock /></el-icon>

                            <el-input-number :min=1 controls-position="right" v-model="server.numberOfSessionsToKeep" :disabled="server.lockedSettings.numberOfSessionsToKeep" />
                        </el-form-item>

                        <el-form-item label="Require Authentication (web, API)" prop="server.webAuthenticationRequired">
                            <el-icon v-if="server.lockedSettings.webAuthenticationRequired" :title="`Locked: ${server.lockedSettings.webAuthenticationRequired}`"><Lock /></el-icon>

                            <el-switch v-model="server.webAuthenticationRequired" :disabled="server.lockedSettings.webAuthenticationRequired" />
                        </el-form-item>

                        <el-form-item label="Disable HTML message sanitisation on display (DANGER!)" prop="server.disableMessageSanitisation">
                            <el-icon v-if="server.lockedSettings.disableMessageSanitisation" :title="`Locked: ${server.lockedSettings.disableMessageSanitisation}`"><Lock /></el-icon>

                            <el-switch v-model="server.disableMessageSanitisation" :disabled="server.lockedSettings.disableMessageSanitisation" />
                        </el-form-item>

                        <el-form-item label="Disable HTML validation in Analysis tab" prop="server.disableHtmlValidation">
                            <el-icon v-if="server.lockedSettings.disableHtmlValidation" :title="`Locked: ${server.lockedSettings.disableHtmlValidation}`"><Lock /></el-icon>

                            <el-switch v-model="server.disableHtmlValidation" :disabled="server.lockedSettings.disableHtmlValidation" />
                        </el-form-item>

                        <el-form-item label="Disable HTML compatibility checks in Analysis tab" prop="server.disableHtmlCompatibilityCheck">
                            <el-icon v-if="server.lockedSettings.disableHtmlCompatibilityCheck" :title="`Locked: ${server.lockedSettings.disableHtmlCompatibilityCheck}`"><Lock /></el-icon>

                            <el-switch v-model="server.disableHtmlCompatibilityCheck" :disabled="server.lockedSettings.disableHtmlCompatibilityCheck" />
                        </el-form-item>
                    </el-tab-pane>
                    <el-tab-pane label="Retention" name="retention" id="settings-retention-tab">
                        <p class="retention-hint">
                            Retention runs in the background every hour (and on demand in Diagnostics). Every deletion is recorded in the audit log.
                            The message count limit above applies immediately when a message arrives.
                        </p>
                        <el-form-item label="Delete messages older than (days, 0 = keep forever)" prop="server.messageRetentionDays">
                            <el-icon v-if="server.lockedSettings.messageRetentionDays" :title="`Locked: ${server.lockedSettings.messageRetentionDays}`"><Lock /></el-icon>
                            <el-input-number id="retention-days" :min="0" :max="3650" controls-position="right" v-model="server.messageRetentionDays" :disabled="server.lockedSettings.messageRetentionDays" />
                        </el-form-item>
                        <el-form-item label="Message storage limit (MB, 0 = no limit)" prop="server.messageRetentionMaxStorageMb">
                            <el-icon v-if="server.lockedSettings.messageRetentionMaxStorageMb" :title="`Locked: ${server.lockedSettings.messageRetentionMaxStorageMb}`"><Lock /></el-icon>
                            <el-input-number id="retention-storage-mb" :min="0" :max="1000000" controls-position="right" v-model="server.messageRetentionMaxStorageMb" :disabled="server.lockedSettings.messageRetentionMaxStorageMb" />
                        </el-form-item>
                        <el-form-item label="When the storage limit is exceeded" prop="server.messageRetentionOverflowAction">
                            <el-icon v-if="server.lockedSettings.messageRetentionOverflowAction" :title="`Locked: ${server.lockedSettings.messageRetentionOverflowAction}`"><Lock /></el-icon>
                            <el-select id="retention-overflow" v-model="server.messageRetentionOverflowAction" :disabled="server.lockedSettings.messageRetentionOverflowAction">
                                <el-option value="WarnOnly" label="Warn only (nothing is deleted)" />
                                <el-option value="DeleteOldest" label="Delete the oldest messages" />
                            </el-select>
                        </el-form-item>
                        <el-form-item label="Keep audit log for (days, 0 = forever, otherwise 30-3650)" prop="server.auditRetentionDays">
                            <el-icon v-if="server.lockedSettings.auditRetentionDays" :title="`Locked: ${server.lockedSettings.auditRetentionDays}`"><Lock /></el-icon>
                            <el-input-number id="audit-retention-days" :min="0" :max="3650" controls-position="right" v-model="server.auditRetentionDays" :disabled="server.lockedSettings.auditRetentionDays" />
                        </el-form-item>
                    </el-tab-pane>

                    <el-tab-pane label="User Settings" name="usersettings" v-if="clientSettings">
                        <el-form-item label="Page size">
                            <el-input-number v-model="clientSettings.pageSize" :min="1" :max="100" controls-position="right" />
                        </el-form-item>

                        <el-form-item label="Auto view new messages as they arrive">
                            <el-switch v-model="clientSettings.autoViewNewMessages" />
                        </el-form-item>

                        <el-form-item label="Dark mode">
                            <el-select v-model="clientSettings.darkMode" style="width: 100%;">
                                <el-option key="follow" label="Follow system" value="follow"></el-option>
                                <el-option key="dark" label="Dark" value="dark"></el-option>
                                <el-option key="light" label="Light" value="light"></el-option>
                            </el-select>
                        </el-form-item>

                        <el-form-item label="Light theme">
                            <el-select v-model="clientSettings.lightTheme" class="lightthemesetting" style="width: 100%;">
                                <el-option key="cream" label="Cream" value="cream"></el-option>
                                <el-option key="white" label="White" value="white"></el-option>
                            </el-select>
                        </el-form-item>

                        <el-form-item label="Invert message preview colours in dark mode">
                            <el-switch v-model="clientSettings.invertPreviewInDarkMode" class="invertpreviewsetting" />
                        </el-form-item>
                    </el-tab-pane>
                    <el-tab-pane label="SMTP Server" name="smtp">


                        <el-form-item label="Port Number (0=auto assign)" prop="server.port">
                            <el-icon v-if="server.lockedSettings.port" :title="`Locked: ${server.lockedSettings.port}`"><Lock /></el-icon>

                            <el-input-number :min=0 :max=65535 controls-position="right" v-model="server.port" :disabled="server.lockedSettings.port" />
                        </el-form-item>

                        <el-form-item label="TLS mode" prop="server.tlsMode">

                            <el-select v-model="server.tlsMode" style="width: 100%;" :disabled="server.lockedSettings.tlsMode">
                                <el-option key="None" label="None" value="None"></el-option>
                                <el-option key="StartTls" label="STARTTLS (client requests TLS after session starts)" value="StartTls"></el-option>
                                <el-option key="ImplicitTls" label="Implicit TLS (TLS immediately)" value="ImplicitTls"></el-option>

                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.tlsMode" :title="`Locked: ${server.lockedSettings.tlsMode}`"><Lock /></el-icon>
                                </template>
                            </el-select>
                        </el-form-item>

                        <el-form-item label="Require Secure Connection" prop="server.secureConnectionRequired">
                            <el-icon v-if="server.lockedSettings.secureConnectionRequired" :title="`Locked: ${server.lockedSettings.secureConnectionRequired}`"><Lock /></el-icon>

                            <el-switch v-model="server.secureConnectionRequired" :disabled="server.lockedSettings.secureConnectionRequired" />
                        </el-form-item>

                        <el-form-item label="Auth Types when not secure connection" prop="server.smtpEnabledAuthTypesWhenNotSecureConnection">

                            <el-select v-model="server.smtpEnabledAuthTypesWhenNotSecureConnection"
                                       multiple
                                       style="width: 100%" :disabled="server.lockedSettings.smtpEnabledAuthTypesWhenNotSecureConnection">
                                <el-option v-for="item in ['ANONYMOUS', 'PLAIN', 'LOGIN', 'CRAM-MD5','XOAUTH2']"
                                           :key="item"
                                           :label="item"
                                           :value="item" />
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.smtpEnabledAuthTypesWhenNotSecureConnection" :title="`Locked: ${server.lockedSettings.smtpEnabledAuthTypesWhenNotSecureConnection}`"><Lock /></el-icon>
                                </template>
                            </el-select>
                        </el-form-item>

                        <el-form-item label="Auth Types when secure connection" prop="server.smtpEnabledAuthTypesWhenSecureConnection">

                            <el-select v-model="server.smtpEnabledAuthTypesWhenSecureConnection"
                                       multiple
                                       style="width: 100%" :disabled="server.lockedSettings.smtpEnabledAuthTypesWhenSecureConnection">
                                <el-option v-for="item in ['ANONYMOUS', 'PLAIN', 'LOGIN', 'CRAM-MD5', 'XOAUTH2']"
                                           :key="item"
                                           :label="item"
                                           :value="item" />
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.smtpEnabledAuthTypesWhenSecureConnection" :title="`Locked: ${server.lockedSettings.smtpEnabledAuthTypesWhenSecureConnection}`"><Lock /></el-icon>
                                </template>
                            </el-select>
                        </el-form-item>

                        <el-form-item label="Allow Any Credentials (off = accounts from Access > Users)" prop="server.smtpAllowAnyCredentials">
                            <el-icon v-if="server.lockedSettings.smtpAllowAnyCredentials" :title="`Locked: ${server.lockedSettings.smtpAllowAnyCredentials}`"><Lock /></el-icon>

                            <el-switch v-model="server.smtpAllowAnyCredentials" :disabled="server.lockedSettings.smtpAllowAnyCredentials" />
                        </el-form-item>

                        <el-form-item label="OAuth2/XOAUTH2 Authority URL" prop="server.oauth2Authority">
                            <el-input v-model="server.oauth2Authority" :disabled="server.lockedSettings.oauth2Authority" placeholder="e.g., https://login.microsoftonline.com/common/v2.0">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.oauth2Authority" :title="`Locked: ${server.lockedSettings.oauth2Authority}`"><Lock /></el-icon>
                                </template>
                            </el-input>
                        </el-form-item>

                        <el-form-item label="OAuth2/XOAUTH2 Audience" prop="server.oauth2Audience">
                            <el-input v-model="server.oauth2Audience" :disabled="server.lockedSettings.oauth2Audience" placeholder="Required when Authority is specified">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.oauth2Audience" :title="`Locked: ${server.lockedSettings.oauth2Audience}`"><Lock /></el-icon>
                                </template>
                            </el-input>
                        </el-form-item>

                        <el-form-item label="OAuth2/XOAUTH2 Issuer" prop="server.oauth2Issuer">
                            <el-input v-model="server.oauth2Issuer" :disabled="server.lockedSettings.oauth2Issuer" placeholder="Optional - defaults to authority's discovery document">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.oauth2Issuer" :title="`Locked: ${server.lockedSettings.oauth2Issuer}`"><Lock /></el-icon>
                                </template>
                            </el-input>
                        </el-form-item>

                        <el-form-item label="Credentials validation expression" prop="server.credentialsValidationExpression">
                            <expressioninput 
                                v-model="server.credentialsValidationExpression" 
                                expression-type="credentials"
                                placeholder="Enter JavaScript expression to validate credentials..."
                                :disabled="server.lockedSettings.credentialsValidationExpression">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.credentialsValidationExpression" :title="`Locked: ${server.lockedSettings.credentialsValidationExpression}`"><Lock /></el-icon>
                                </template>
                            </expressioninput>
                        </el-form-item>

                        <el-form-item label="Recipient validation expression" prop="server.recipientValidationExpression">
                            <expressioninput 
                                v-model="server.recipientValidationExpression" 
                                expression-type="recipient"
                                placeholder="Enter JavaScript expression to validate recipients..."
                                :disabled="server.lockedSettings.recipientValidationExpression">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.recipientValidationExpression" :title="`Locked: ${server.lockedSettings.recipientValidationExpression}`"><Lock /></el-icon>
                                </template>
                            </expressioninput>
                        </el-form-item>

                        <el-form-item label="Message validation expression" prop="server.messageValidationExpression">
                            <expressioninput 
                                v-model="server.messageValidationExpression" 
                                expression-type="message"
                                placeholder="Enter JavaScript expression to validate messages..."
                                :disabled="server.lockedSettings.messageValidationExpression">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.messageValidationExpression" :title="`Locked: ${server.lockedSettings.messageValidationExpression}`"><Lock /></el-icon>
                                </template>
                            </expressioninput>
                        </el-form-item>

                        <el-form-item label="Command validation expression" prop="server.commandValidationExpression">
                            <expressioninput 
                                v-model="server.commandValidationExpression" 
                                expression-type="command"
                                placeholder="Enter JavaScript expression to validate commands..."
                                :disabled="server.lockedSettings.commandValidationExpression">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.commandValidationExpression" :title="`Locked: ${server.lockedSettings.commandValidationExpression}`"><Lock /></el-icon>
                                </template>
                            </expressioninput>
                        </el-form-item>
                    </el-tab-pane>


                    <el-tab-pane label="IMAP Server" name="imap">
                        <el-form-item label="Port Number (0=auto assign)" prop="server.imapPort">
                            <el-icon v-if="server.lockedSettings.imapPort" :title="`Locked: ${server.lockedSettings.imapPort}`"><Lock /></el-icon>
                            <el-input-number :min=0 :max=65535 controls-position="right" v-model="server.imapPort" :disabled="server.lockedSettings.imapPort">
                            </el-input-number>
                        </el-form-item>
                        <el-form-item label="TLS mode" prop="server.imapTlsMode">
                            <el-icon v-if="server.lockedSettings.imapTlsMode" :title="`Locked: ${server.lockedSettings.imapTlsMode}`"><Lock /></el-icon>
                            <el-select v-model="server.imapTlsMode" style="width: 100%;" :disabled="server.lockedSettings.imapTlsMode">
                                <el-option key="None" label="None" value="None"></el-option>
                                <el-option key="StartTls" label="STARTTLS (client requests TLS after session starts)" value="StartTls"></el-option>
                                <el-option key="ImplicitTls" label="Implicit TLS (TLS immediately, usually port 993)" value="ImplicitTls"></el-option>
                            </el-select>
                        </el-form-item>
                        <el-form-item label="Require Secure Connection" prop="server.imapSecureConnectionRequired">
                            <el-icon v-if="server.lockedSettings.imapSecureConnectionRequired" :title="`Locked: ${server.lockedSettings.imapSecureConnectionRequired}`"><Lock /></el-icon>
                            <el-switch v-model="server.imapSecureConnectionRequired" :disabled="server.lockedSettings.imapSecureConnectionRequired" />
                        </el-form-item>
                    </el-tab-pane>
                    <el-tab-pane label="POP3 Server" name="pop3">
                        <el-form-item label="Port Number (0=auto assign)" prop="server.pop3Port">
                            <el-icon v-if="server.lockedSettings.pop3Port" :title="`Locked: ${server.lockedSettings.pop3Port}`"><Lock /></el-icon>
                            <el-input-number :min=0 :max=65535 controls-position="right" v-model="server.pop3Port" :disabled="server.lockedSettings.pop3Port">
                            </el-input-number>
                        </el-form-item>
                        <el-form-item label="TLS mode" prop="server.pop3TlsMode">
                            <el-icon v-if="server.lockedSettings.pop3TlsMode" :title="`Locked: ${server.lockedSettings.pop3TlsMode}`"><Lock /></el-icon>
                            <el-select v-model="server.pop3TlsMode" style="width: 100%;" :disabled="server.lockedSettings.pop3TlsMode">
                                <el-option key="None" label="None" value="None"></el-option>
                                <el-option key="StartTls" label="STARTTLS (client requests TLS after session starts)" value="StartTls"></el-option>
                                <el-option key="ImplicitTls" label="Implicit TLS (TLS immediately)" value="ImplicitTls"></el-option>
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.pop3TlsMode" :title="`Locked: ${server.lockedSettings.pop3TlsMode}`"><Lock /></el-icon>
                                </template>
                            </el-select>
                        </el-form-item>
                        <el-form-item label="Require Secure Connection" prop="server.pop3SecureConnectionRequired">
                            <el-icon v-if="server.lockedSettings.pop3SecureConnectionRequired" :title="`Locked: ${server.lockedSettings.pop3SecureConnectionRequired}`"><Lock /></el-icon>
                            <el-switch v-model="server.pop3SecureConnectionRequired" :disabled="server.lockedSettings.pop3SecureConnectionRequired" />
                        </el-form-item>
                    </el-tab-pane>
                    
                    <el-tab-pane label="Message Relay" name="relay">
                        <!-- Etap 10b (ADR-012, ADR-028): jawna zgoda na zewnętrzny relay i dostarczanie, domyślnie wyłączona. -->
                        <el-alert id="relay-state-alert" :type="relayStateAlertType" :title="relayStateAlertTitle" :closable="false" show-icon style="margin-bottom: 12px">
                            {{ relayStateAlertText }}
                        </el-alert>

                        <el-form-item label="Allow external relay and delivery" prop="server.relayEnabled">
                            <el-icon v-if="server.lockedSettings.relayEnabled" :title="`Locked: ${server.lockedSettings.relayEnabled}`"><Lock /></el-icon>
                            <el-switch id="relay-enabled-switch" v-model="server.relayEnabled" :disabled="server.lockedSettings.relayEnabled" />
                        </el-form-item>

                        <el-form-item label="Configure relay SMTP server" prop="isRelayEnabled">
                            <el-icon v-if="server.lockedSettings.relaySmtpServer" :title="`Locked: ${server.lockedSettings.relaySmtpServer}`"><Lock /></el-icon>

                            <el-switch v-model="isRelayEnabled" :disabled="server.lockedSettings.relaySmtpServer" />
                        </el-form-item>

                        <el-form-item label="SMTP server" prop="server.relaySmtpServer" v-show="isRelayEnabled">

                            <el-input v-model="server.relaySmtpServer" :disabled="server.lockedSettings.relaySmtpServer">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.relaySmtpServer" :title="`Locked: ${server.lockedSettings.relaySmtpServer}`"><Lock /></el-icon>
                                </template>
                            </el-input>
                        </el-form-item>

                        <el-form-item label="SMTP port" prop="server.relaySmtpPort" v-show="isRelayEnabled">

                            <el-input-number :min=1 :max=65535 controls-position="right" v-model="server.relaySmtpPort" :disabled="server.lockedSettings.relaySmtpPort">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.relaySmtpPort" :title="`Locked: ${server.lockedSettings.relaySmtpPort}`"><Lock /></el-icon>
                                </template>
                            </el-input-number>
                        </el-form-item>

                        <el-form-item label="TLS mode" prop="server.relayTlsMode" v-show="isRelayEnabled">

                            <el-select v-model="server.relayTlsMode" :disabled="server.lockedSettings.relayTlsMode">
                                <el-option key="None" label="None" value="None"></el-option>
                                <el-option key="Auto" label="Auto" value="Auto"></el-option>
                                <el-option key="SslOnConnect" label="TLS on connect" value="SslOnConnect"></el-option>
                                <el-option key="StartTls" label="STARTTLS" value="StartTls"></el-option>
                                <el-option key="StartTlsWhenAvailable" label="STARTTLS if available" value="StartTlsWhenAvailable"></el-option>

                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.relayTlsMode" :title="`Locked: ${server.lockedSettings.relayTlsMode}`"><Lock /></el-icon>
                                </template>
                            </el-select>
                        </el-form-item>

                        <el-form-item label="Login" prop="server.relayLogin" v-show="isRelayEnabled">

                            <el-input v-model="server.relayLogin" :disabled="server.lockedSettings.relayLogin">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.relayLogin" :title="`Locked: ${server.lockedSettings.relayLogin}`"><Lock /></el-icon>
                                </template>
                            </el-input>
                        </el-form-item>

                        <el-form-item label="Password" prop="server.relayPassword" v-show="isRelayEnabled">

                            <el-input type="password" v-model="server.relayPassword" :disabled="server.lockedSettings.relayPassword" placeholder="Leave blank to keep current password">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.relayPassword" :title="`Locked: ${server.lockedSettings.relayPassword}`"><Lock /></el-icon>
                                </template>
                            </el-input>
                        </el-form-item>

                        <el-form-item label="Sender Address - leave blank to use original sender" prop="server.relaySenderAddress" v-show="isRelayEnabled">

                            <el-input v-model="server.relaySenderAddress" :disabled="server.lockedSettings.relaySenderAddress">
                                <template #prefix>
                                    <el-icon v-if="server.lockedSettings.relaySenderAddress" :title="`Locked: ${server.lockedSettings.relaySenderAddress}`"><Lock /></el-icon>
                                </template>
                            </el-input>
                        </el-form-item>

                        <!-- ADR-048: co i dokąd wychodzi, określają wyłącznie reguły relay administratora (zakładka Relay rules). -->
                        <el-alert id="relay-rules-hint" type="info" :closable="false" show-icon style="margin-top: 12px"
                                  title="Which messages are relayed, and where, is decided only by relay rules (Settings > Relay rules). Without rules nothing leaves, even when relay is allowed." />

                    </el-tab-pane>
                    <el-tab-pane label="Mailboxes" name="mailboxes">

                        <el-form-item label="Deliver messages to sending user's default mailbox" prop="server.deliverMessagesToUsersDefaultMailbox">
                            <el-icon v-if="server.lockedSettings.deliverMessagesToUsersDefaultMailbox" :title="`Locked: ${server.lockedSettings.deliverMessagesToUsersDefaultMailbox}`"><Lock /></el-icon>

                            <el-switch v-model="server.deliverMessagesToUsersDefaultMailbox" :disabled="server.lockedSettings.deliverMessagesToUsersDefaultMailbox" />
                        </el-form-item>
                        <div class="el-form-item__hint" style="margin: -8px 0 12px; font-size: 12px; opacity: .75;">
                            The default mailbox of each account is set in Access &gt; Users (edit account &gt; Default mailbox).
                        </div>

                        <el-form-item>
                            Mailboxes:       <el-icon v-if="server.lockedSettings.mailboxes" :title="`Locked: ${server.lockedSettings.mailboxes}`"><Lock /></el-icon>

                        </el-form-item>



                        <div v-for="(mailbox, index) in server.mailboxes" :key="index" class="mailbox-card">
                            <el-form-item :prop="'server.mailboxes[' + index + ']'" :rules="{validator: checkMailboxNameUnique}">
                                <!-- Mailbox Header with Order Controls -->
                                <div class="mailbox-header">
                                    <el-button @click="server.mailboxes.splice(index, 1); server.mailboxes.splice(index-1, 0, mailbox);" :disabled="server.lockedSettings.mailboxes || index==0" title="Move up">
                                        <el-icon><ArrowUp /></el-icon>
                                    </el-button>
                                    <el-button @click="server.mailboxes.splice(index, 1); server.mailboxes.splice(index+1, 0, mailbox) " :disabled="server.lockedSettings.mailboxes || index==server.mailboxes.length-1" title="Move down">
                                        <el-icon><ArrowDown /></el-icon>
                                    </el-button>
                                    <span style="font-weight: bold; font-size: 16px;">Mailbox #{{ index + 1 }}</span>
                                </div>

                                <!-- Name Field with Delete Button -->
                                <div style="display: flex; gap: 15px; align-items: flex-start; margin-bottom: 15px;">
                                    <el-form-item label="Name" :prop="'server.mailboxes[' + index + '].name'" :rules="{required: true, message: 'Required'}" style="flex: 1; margin-bottom: 0;">
                                        <el-input v-model="mailbox.name" :disabled="server.lockedSettings.mailboxes" placeholder="e.g., Sales, Support">
                                        </el-input>
                                    </el-form-item>
                                    <div style="display: flex; align-items: flex-end; padding-bottom: 0;">
                                        <el-button type="danger" title="Delete this entire mailbox" @click="server.mailboxes.splice(index, 1)" :disabled="server.lockedSettings.mailboxes">
                                            <el-icon><Delete /></el-icon> Delete
                                        </el-button>
                                    </div>
                                </div>
                                
                                <!-- Responsive Filters Grid: Recipients | Headers | Source -->
                                <div style="display: flex; flex-wrap: wrap; gap: 20px; align-items: flex-start;">
                                    
                                    <!-- Recipients Section -->
                                    <div style="flex: 1; min-width: 280px;">
                                        <div style="font-weight: bold; margin-bottom: 10px; display: flex; align-items: center; gap: 8px;">
                                            <el-icon><Message /></el-icon>
                                            Recipients
                                        </div>
                                        <el-form-item :prop="'server.mailboxes[' + index + '].recipients'" :rules="{required: true, message: 'Required'}" style="margin-bottom: 8px;">
                                            <el-input v-model="mailbox.recipients" :disabled="server.lockedSettings.mailboxes" placeholder="e.g., *@example.com">
                                            </el-input>
                                        </el-form-item>
                                        <div class="filter-hint">
                                            Exact: <code>user@example.com</code> | Wildcard: <code>*@example.com</code> | Regex: <code>/pattern/</code>
                                        </div>
                                    </div>
                                    
                                    <!-- Header Filters Section -->
                                    <div style="flex: 1; min-width: 280px;">
                                        <div style="font-weight: bold; margin-bottom: 10px; display: flex; align-items: center; gap: 8px;">
                                            <el-icon><Filter /></el-icon>
                                            Headers (optional)
                                        </div>
                                        
                                        <div v-if="!mailbox.headerFilters || mailbox.headerFilters.length === 0" class="filter-empty">
                                            No header filters
                                        </div>
                                        
                                        <!-- Each Header Filter -->
                                        <div v-for="(filter, filterIndex) in mailbox.headerFilters" :key="filterIndex" class="filter-item filter-item--header">
                                            <div style="margin-bottom: 6px;">
                                                <el-form-item label="Header" :prop="'server.mailboxes[' + index + '].headerFilters[' + filterIndex + '].header'" :rules="{required: true, message: 'Required'}" style="margin-bottom: 4px;">
                                                    <el-input v-model="filter.header" placeholder="e.g., X-Application" :disabled="server.lockedSettings.mailboxes" size="small">
                                                    </el-input>
                                                </el-form-item>
                                            </div>
                                            <div style="margin-bottom: 6px;">
                                                <el-form-item label="Pattern" :prop="'server.mailboxes[' + index + '].headerFilters[' + filterIndex + '].pattern'" :rules="{required: true, message: 'Required'}" style="margin-bottom: 0;">
                                                    <el-input v-model="filter.pattern" placeholder="e.g., value, /regex/" :disabled="server.lockedSettings.mailboxes" size="small">
                                                    </el-input>
                                                </el-form-item>
                                            </div>
                                            <el-button type="warning" size="small" @click="mailbox.headerFilters.splice(filterIndex, 1)" :disabled="server.lockedSettings.mailboxes" title="Remove this header filter">
                                                <el-icon><Close /></el-icon> Remove
                                            </el-button>
                                        </div>
                                        
                                        <el-button size="small" @click="addHeaderFilter(mailbox)" :disabled="server.lockedSettings.mailboxes" style="margin-top: 4px;">
                                            <el-icon><Plus /></el-icon> Add Header
                                        </el-button>
                                        <div class="filter-hint">
                                            <code>value</code> | <code>*value*</code> | <code>/regex/</code>
                                        </div>
                                    </div>

                                    <!-- Source Filters Section -->
                                    <div style="flex: 1; min-width: 280px;">
                                        <div style="font-weight: bold; margin-bottom: 10px; display: flex; align-items: center; gap: 8px;">
                                            <el-icon><Connection /></el-icon>
                                            Source (optional)
                                        </div>
                                        
                                        <div v-if="!mailbox.sourceFilters || mailbox.sourceFilters.length === 0" class="filter-empty">
                                            No source filters
                                        </div>
                                        
                                        <!-- Each Source Filter -->
                                        <div v-for="(filter, filterIndex) in mailbox.sourceFilters" :key="'source-' + filterIndex" class="filter-item filter-item--source">
                                            <div style="margin-bottom: 6px;">
                                                <el-form-item label="Pattern" :prop="'server.mailboxes[' + index + '].sourceFilters[' + filterIndex + '].pattern'" :rules="{required: true, message: 'Required'}" style="margin-bottom: 0;">
                                                    <el-input v-model="filter.pattern" placeholder="e.g., *.example.org, 192.168.*" :disabled="server.lockedSettings.mailboxes" size="small">
                                                    </el-input>
                                                </el-form-item>
                                            </div>
                                            <el-button type="warning" size="small" @click="mailbox.sourceFilters.splice(filterIndex, 1)" :disabled="server.lockedSettings.mailboxes" title="Remove this source filter">
                                                <el-icon><Close /></el-icon> Remove
                                            </el-button>
                                        </div>
                                        
                                        <el-button size="small" @click="addSourceFilter(mailbox)" :disabled="server.lockedSettings.mailboxes" style="margin-top: 4px;">
                                            <el-icon><Plus /></el-icon> Add Source
                                        </el-button>
                                        <div class="filter-hint">
                                            <code>host.com</code> | <code>*.example.org</code> | <code>192.168.*</code>
                                        </div>
                                    </div>
                                </div>
                            </el-form-item>
                        </div>
                        <el-button size="small" @click="server.mailboxes.splice(0, 0, createNewMailbox())" :disabled="server.lockedSettings.mailboxes">
                            <el-icon><Plus /></el-icon> New Mailbox
                        </el-button>


                    </el-tab-pane>
                    <el-tab-pane label="Desktop" name="desktop" v-if="server.isDesktopApp">



                        <el-form-item label="Minimise to system notification tray icon" prop="server.desktopMinimiseToTrayIcon">

                            <el-icon v-if="server.lockedSettings.desktopMinimiseToTrayIcon" :title="`Locked: ${server.lockedSettings.desktopMinimiseToTrayIcon}`"><Lock /></el-icon>

                            <el-switch v-model="server.desktopMinimiseToTrayIcon" :disabled="server.lockedSettings.desktopMinimiseToTrayIcon">
                            </el-switch>

                        </el-form-item>
                    </el-tab-pane>
                    <el-tab-pane label="Listeners" name="listeners" id="settings-listeners-tab" lazy>
                        <div class="settings-panel"><listeneradmin v-if="activeTab === 'listeners'" class="fill" :connection="connection" /></div>
                    </el-tab-pane>
                    <el-tab-pane label="TLS certificate" name="tlscertificate" id="settings-tlscertificate-tab" lazy>
                        <div class="settings-panel"><tlscertificate v-if="activeTab === 'tlscertificate'" class="fill" /></div>
                    </el-tab-pane>
                    <el-tab-pane label="Entra ID" name="entra" id="settings-entra-tab" lazy>
                        <div class="settings-panel"><entrasettings v-if="activeTab === 'entra'" class="fill" /></div>
                    </el-tab-pane>
                    <el-tab-pane label="Branding" name="branding" id="settings-branding-tab" lazy>
                        <div class="settings-panel"><brandingsettings v-if="activeTab === 'branding'" class="fill" /></div>
                    </el-tab-pane>
                    <el-tab-pane label="Export access" name="exportaccess" id="settings-exportaccess-tab" lazy>
                        <div class="settings-panel"><exportpermissions v-if="activeTab === 'exportaccess'" class="fill" /></div>
                    </el-tab-pane>
                    <el-tab-pane label="Passkeys" name="passkeys" id="settings-passkeys-tab" lazy>
                        <div class="settings-panel"><passkeysettings v-if="activeTab === 'passkeys'" class="fill" /></div>
                    </el-tab-pane>
                    <el-tab-pane label="API tokens" name="apitokens" id="settings-apitokens-tab" lazy>
                        <div class="settings-panel"><apitokenadmin v-if="activeTab === 'apitokens'" class="fill" /></div>
                    </el-tab-pane>
                    <el-tab-pane label="Relay rules" name="relayrules" id="settings-relayrules-tab" lazy>
                        <div class="settings-panel"><relayrules v-if="activeTab === 'relayrules'" class="fill" /></div>
                    </el-tab-pane>
                </el-tabs>
                </div>
            </el-form>
        </div>

        <template #footer>
            <span class="dialog-footer">
                <el-button v-if="!isPanelTab" id="settings-save" @click="save" :disabled="saving" :loading="saving">Save</el-button>
                <el-button v-else @click="handleClose">Close</el-button>
            </span>
        </template>
    </el-dialog>
</template>

<script lang="ts">

    import { FormInstance, ElMessageBox } from 'element-plus'
    import { Component, Vue, Prop, Watch, toNative, Emit } from "vue-facing-decorator";
    import HubConnectionManager from "../HubConnectionManager";
    import { Mutex } from "async-mutex";
    import ServerController from "../ApiClient/ServerController";
    import Server from "../ApiClient/Server";
    import ExpressionInput from "./expressioninput.vue";
    import ClientSettingsManager from "../ApiClient/ClientSettingsManager";
    import ClientSettings from "../ApiClient/ClientSettings";
    import ListenerAdmin from "./listeneradmin.vue";
    import TlsCertificate from "./tlscertificate.vue";
    import EntraSettings from "./entrasettings.vue";
    import BrandingSettings from "./brandingsettings.vue";
    import ExportPermissions from "./exportpermissions.vue";
    import RelayRules from "./relayrules.vue";
    import ApiTokenAdmin from "./apitokenadmin.vue";
    import PasskeySettingsPanel from "./passkeysettings.vue";
    import { settingsPanelTabs, settingsNavGroups, settingsTabLabels } from "./utils/tabGroups";

    @Component({
        components: {
            expressioninput: ExpressionInput,
            listeneradmin: ListenerAdmin,
            tlscertificate: TlsCertificate,
            entrasettings: EntraSettings,
            brandingsettings: BrandingSettings,
            exportpermissions: ExportPermissions,
            relayrules: RelayRules,
            apitokenadmin: ApiTokenAdmin,
            passkeysettings: PasskeySettingsPanel
        }
    })
    class SettingsDialog extends Vue {

        @Prop({ default: null })
        connection: HubConnectionManager | null = null;

        /** Tab shown when the dialog opens (e.g. "listeners" from the deep link #/listeners). */
        @Prop({ default: "general" })
        tab: string = "general";

        activeTab: string = "general";

        settingsTabLabels = settingsTabLabels;

        /** Navigation groups without the sections that are not available (Desktop outside the desktop app, User Settings without client settings). */
        get visibleNavGroups() {
            const hidden = new Set<string>();
            if (!this.server?.isDesktopApp) hidden.add("desktop");
            if (!this.clientSettings) hidden.add("usersettings");
            return settingsNavGroups
                .map(g => ({ ...g, tabs: g.tabs.filter(t => !hidden.has(t)) }))
                .filter(g => g.tabs.length > 0);
        }

        selectTab(name: string) {
            this.activeTab = name;
            this.onTabChange(name);
        }

        get isPanelTab(): boolean {
            return settingsPanelTabs.includes(this.activeTab);
        }

        @Watch("tab", { immediate: true })
        onTabPropChanged(value: string) {
            if (value) this.activeTab = value;
        }

        @Emit("tabchange")
        onTabChange(name: string | number) {
            return String(name);
        }

        error: Error | null = null;
        private mutex = new Mutex();
        loading: boolean = true;
        saving: boolean = false;
        server: Server | null = null;
        clientSettings: ClientSettings | null = null;

        get rules() {
            let result = {
                server: {
                    hostName: [{ required: true, message: 'Hostname is required' }],
                    port: [{ required: true, message: 'Port number is required' }],
                    numberOfMessagesToKeep: [{ required: true, message: '# of Messages to Keep is required' }],
                    numberOfSessionsToKeep: [{ required: true, message: '# of Sessions to Keep is required' }],
                    relaySmtpServer: [] as object[],
                    relaySmtpPort: [] as object[],
                    auditRetentionDays: [{ validator: (rule: any, value: any, callback: any) =>
                        (value === 0 || (value >= 30 && value <= 3650)) ? callback() : callback(new Error("0 (keep forever) or 30-3650 days")) }],
                }
            };

            if (this.isRelayEnabled) {
                result.server.relaySmtpServer.push({ required: true, message: "SMTP server is required if relaying enabled" });
                result.server.relaySmtpPort.push({ required: true, message: "SMTP port is required if relaying enabled" });
            }

            return result;

        }

        checkMailboxNameUnique(rule: any, value: any, callback: any) {
            if (value.name === "Default") {
                callback(new Error("Name cannot be 'Default'"));
            }
            else if (value && this.server?.mailboxes.filter(u => u != value).find(u => u.name == value.name)) {
                callback(new Error('Name must be unique'));
            } else {
                callback();
            }

        }

        @Prop()
        visible: boolean = false;

        @Emit("closed")
        handleClose() {
            return;
        }


        /** Etap 10b: rozmiar w MB w formularzu, w API bajty (0 = bez limitu). */
        get maxMessageSizeMb(): number {
            const bytes = this.server?.maxMessageSize ?? 0;
            return bytes > 0 ? Math.round(bytes / (1024 * 1024)) : 0;
        }

        set maxMessageSizeMb(value: number) {
            if (this.server) {
                this.server.maxMessageSize = value && value > 0 ? Math.round(value) * 1024 * 1024 : 0;
            }
        }

        /** Etap 10b (ADR-028): stan relay liczony z formularza, żeby administrator widział skutek przed zapisem. */
        get relayStateAlertType(): string {
            if (!this.server?.relayEnabled) return "success";
            return this.isRelayEnabled && this.server.relaySmtpServer ? "error" : "warning";
        }

        get relayStateAlertTitle(): string {
            if (!this.server?.relayEnabled) return "External relay and delivery: OFF";
            return this.isRelayEnabled && this.server.relaySmtpServer
                ? "External relay and delivery: ON"
                : "External relay and delivery: ON, but no SMTP server configured";
        }

        get relayStateAlertText(): string {
            if (!this.server?.relayEnabled) {
                return "No message leaves Huherko FakeSMTP. Auto-relay, Relay, Reply and Compose are blocked, even if an SMTP server is configured below.";
            }
            return this.isRelayEnabled && this.server.relaySmtpServer
                ? `Messages matching the relay rules (Settings > Relay rules) can leave Huherko FakeSMTP through ${this.server.relaySmtpServer}:${this.server.relaySmtpPort}. Without rules nothing leaves.`
                : "Nothing is sent until a relay SMTP server is configured below.";
        }

        private initialRelayEnabled: boolean = false;

        private isRelayEnabledValue: boolean = false;
        get isRelayEnabled() {
            return this.isRelayEnabledValue;
        }

        set isRelayEnabled(value: boolean) {
            this.isRelayEnabledValue = value;
            if (!this.isRelayEnabledValue && this.server) {
                this.server.relaySmtpServer = "";
                this.server.relayAutomaticEmails.splice(0, this.server.relayAutomaticEmails.length);
            }
        }

        addHeaderFilter(mailbox: any) {
            if (!mailbox.headerFilters) {
                mailbox.headerFilters = [];
            }
            mailbox.headerFilters.push({
                header: '',
                pattern: ''
            });
        }

        addSourceFilter(mailbox: any) {
            if (!mailbox.sourceFilters) {
                mailbox.sourceFilters = [];
            }
            mailbox.sourceFilters.push({
                pattern: ''
            });
        }

        createNewMailbox() {
            return {
                name: '',
                recipients: '',
                headerFilters: [],
                sourceFilters: []
            };
        }

        async save() {
            this.saving = true;
            this.error = null;
            try {
                let valid = await (this.$refs["form"] as FormInstance).validate()

                if (valid) {
                    // Etap 10b (ADR-028): włączenie zewnętrznego relay wymaga świadomego potwierdzenia.
                    if (this.server!.relayEnabled && !this.initialRelayEnabled) {
                        try {
                            await ElMessageBox.confirm(
                                "Messages will be able to leave Huherko FakeSMTP through the relay SMTP server (auto-relay, Relay, Reply, Compose). Turn on external relay and delivery?",
                                "Allow external relay and delivery",
                                { confirmButtonText: "Turn on", cancelButtonText: "Cancel", type: "warning" });
                        } catch {
                            return;
                        }
                    }

                    // Save user settings
                    if (this.clientSettings) {
                        ClientSettingsManager.updateClientSettings({
                            pageSize: this.clientSettings.pageSize,
                            autoViewNewMessages: this.clientSettings.autoViewNewMessages,
                            darkMode: this.clientSettings.darkMode,
                            invertPreviewInDarkMode: this.clientSettings.invertPreviewInDarkMode,
                            lightTheme: this.clientSettings.lightTheme
                        });
                    }

                    await new ServerController().updateServer(this.server!);
                    this.handleClose();
                }
            } catch (e: any) {
                this.error = e;
            } finally {
                this.saving = false;
            }
        }

        async refresh(silent: boolean = false) {
            var unlock = await this.mutex.acquire();

            try {
                this.error = null;
                this.loading = !silent;

                // Etap 10b: kopia, żeby niezapisane zmiany formularza (np. przełącznik relay) nie zmieniały
                // współdzielonego obiektu serwera, który pokazują pasek stanu i przyciski Compose/Relay.
                this.server = JSON.parse(JSON.stringify(await this.connection.getServer())) as Server;
                this.clientSettings = await ClientSettingsManager.getClientSettings();
                this.isRelayEnabled = !!this.server.relaySmtpServer;
                this.initialRelayEnabled = !!this.server.relayEnabled;
            } catch (e: any) {
                this.error = e;
            } finally {
                this.loading = false;
                unlock();
            }
        }

        async mounted() {
            await this.refresh();
        }

        @Watch("connection")
        onConnectionChanged() {
            if (this.connection) {
                this.connection.onServerChanged( async () => {
                    await this.refresh();
                });

                this.connection.addOnConnectedCallback(() => this.refresh());
            }
        }
    }

    export default toNative(SettingsDialog)
</script>

<style scoped>
.retention-hint {
    font-size: 0.85em;
    color: var(--el-text-color-secondary);
    margin: 0 0 10px 0;
}

.mailbox-card {
    margin-bottom: 20px;
    padding: 15px;
    border: 2px solid var(--el-border-color);
    border-radius: 8px;
    background-color: var(--el-fill-color-light);
    position: relative;
}

.mailbox-header {
    display: flex;
    gap: 10px;
    align-items: center;
    margin-bottom: 15px;
    padding-bottom: 10px;
    border-bottom: 1px solid var(--el-border-color-light);
}

.filter-hint {
    font-size: 11px;
    color: var(--el-text-color-secondary);
    margin-top: 6px;
    padding-left: 4px;
}

.filter-empty {
    color: var(--el-text-color-placeholder);
    font-style: italic;
    margin-bottom: 10px;
    padding: 10px;
    background-color: var(--el-fill-color-light);
    border-radius: 4px;
    font-size: 12px;
}

.filter-item {
    margin-bottom: 8px;
    padding: 10px;
    border-width: 1px;
    border-style: solid;
    border-left-width: 4px;
    border-radius: 4px;
}

.filter-item--header {
    border-color: var(--el-color-primary);
    background-color: var(--el-color-primary-light-9);
}

.filter-item--source {
    border-color: var(--el-color-success);
    background-color: var(--el-color-success-light-9);
}
.settings-panel { height: 60vh; display: flex; flex-direction: column; overflow: auto; }

.settings-layout { display: flex; gap: 16px; align-items: flex-start; }
.settings-nav { flex: 0 0 190px; max-height: 76vh; overflow-y: auto; border-right: 1px solid var(--el-border-color-light); padding-right: 8px; }
.settings-nav-heading { font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: .04em; color: var(--el-text-color-secondary); margin: 12px 8px 4px; }
.settings-nav-group:first-child .settings-nav-heading { margin-top: 0; }
.settings-nav-item { display: block; width: 100%; text-align: left; background: none; border: 0; border-radius: 4px; padding: 5px 10px; font: inherit; color: var(--el-text-color-primary); cursor: pointer; }
.settings-nav-item:hover { background: var(--el-fill-color-light); }
.settings-nav-item.active { background: var(--el-color-primary-light-9); color: var(--el-color-primary); font-weight: 600; }
.settings-nav-select { display: none; width: 100%; margin-bottom: 12px; }
.settings-tabs { flex: 1 1 auto; min-width: 0; }
.settings-tabs :deep(.el-tabs__header) { display: none; }
@media (max-width: 800px) {
    .settings-layout { flex-direction: column; align-items: stretch; gap: 0; }
    .settings-nav { display: none; }
    .settings-nav-select { display: block; }
    /* Narrow screens: labels above the fields so that nothing is squeezed or cut off. */
    .settings-tabs :deep(.el-form-item) { flex-wrap: wrap; }
    .settings-tabs :deep(.el-form-item__label) { width: 100%; justify-content: flex-start; text-align: left; line-height: 1.4; margin-bottom: 4px; }
    .settings-tabs :deep(.el-form-item__content) { flex: 1 1 100%; min-width: 0; }
}
</style>
