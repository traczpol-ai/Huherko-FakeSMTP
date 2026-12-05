using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.TUI
{
    /// <summary>
    /// Settings dialog with form-like layout for editing configuration
    /// </summary>
    public class SettingsDialog : Dialog
    {
        private readonly IHost host;
        private readonly string dataDir;
        
        // Server settings
        private TextField smtpPortField;
        private TextField hostnameField;
        private CheckBox remoteConnectionsCheck;
        private TextField imapPortField;
        private TextField pop3PortField;
        private TextField basePathField;
        private TextField bindAddressField;
        private CheckBox disableIPv6Check;
        
        // Storage settings
        private TextField messagesToKeepField;
        private TextField sessionsToKeepField;
        private TextField databaseField;
        
        // TLS settings
        private DropDownList tlsModeCombo;
        private TextField tlsCertificateField;
        private TextField tlsCertificatePasswordField;
        private CheckBox secureConnectionRequiredCheck;
        
        // Authentication settings
        private CheckBox authenticationRequiredCheck;
        private CheckBox smtpAllowAnyCredentialsCheck;
        private CheckBox webAuthenticationRequiredCheck;
        
        // Message processing settings
        private CheckBox disableMessageSanitisationCheck;
        private CheckBox disableHtmlValidationCheck;
        private CheckBox disableHtmlCompatibilityCheckCheck;
        private TextField maxMessageSizeField;
        
        // Relay settings
        private TextField relayServerField;
        private TextField relayPortField;
        private TextField relayUsernameField;
        private TextField relayPasswordField;
        private TextField relaySenderAddressField;
        private DropDownList relayTlsModeCombo;

        public SettingsDialog(IHost host, string dataDir)
        {
            Title = "Settings";
            Width = 100;
            Height = 40;
            this.host = host;
            this.dataDir = dataDir;
            CreateUI();
        }

        private void CreateUI()
        {
            // Create a scrollable view for all settings
            var scrollView = new View()
            {
                X = 0,
                Y = 0,
                Width = Dim.Fill(),
                Height = Dim.Fill(),
                CanFocus = true
            };
            scrollView.SetContentSize(new System.Drawing.Size(90, 60));
            scrollView.ViewportSettings |= ViewportSettingsFlags.HasVerticalScrollBar;

            var contentView = new View()
            {
                X = 0,
                Y = 0,
                Width = 90,
                Height = 60
            };

            var y = 0;

            // SMTP Server Settings section
            contentView.Add(new Label
            {
                Text = "═══ SMTP Server Settings ═══",
                X = 1,
                Y = y++,
                SchemeName = "Dialog"
            });

            contentView.Add(new Label
            {
                Text = "Port:",
                X = 3,
                Y = y
            });
            smtpPortField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 10
            };
            contentView.Add(smtpPortField);

            contentView.Add(new Label
            {
                Text = "Hostname:",
                X = 3,
                Y = y
            });
            hostnameField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 40
            };
            contentView.Add(hostnameField);

            contentView.Add(new Label
            {
                Text = "Base Path:",
                X = 3,
                Y = y
            });
            basePathField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 40
            };
            contentView.Add(basePathField);

            contentView.Add(new Label
            {
                Text = "Bind Address:",
                X = 3,
                Y = y
            });
            bindAddressField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 30
            };
            contentView.Add(bindAddressField);

            remoteConnectionsCheck = new CheckBox
            {
                Text = "Allow Remote Connections",
                X = 3,
                Y = y++
            };
            contentView.Add(remoteConnectionsCheck);

            disableIPv6Check = new CheckBox
            {
                Text = "Disable IPv6",
                X = 3,
                Y = y++
            };
            contentView.Add(disableIPv6Check);

            y++; // Blank line

            // IMAP/POP3 Settings section
            contentView.Add(new Label
            {
                Text = "═══ IMAP/POP3 Settings ═══",
                X = 1,
                Y = y++,
                SchemeName = "Dialog"
            });

            contentView.Add(new Label
            {
                Text = "IMAP Port:",
                X = 3,
                Y = y
            });
            imapPortField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 10
            };
            contentView.Add(imapPortField);

            contentView.Add(new Label
            {
                Text = "POP3 Port:",
                X = 3,
                Y = y
            });
            pop3PortField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 10
            };
            contentView.Add(pop3PortField);

            y++; // Blank line

            // TLS Settings section
            contentView.Add(new Label
            {
                Text = "═══ TLS/Security Settings ═══",
                X = 1,
                Y = y++,
                SchemeName = "Dialog"
            });

            contentView.Add(new Label
            {
                Text = "TLS Mode:",
                X = 3,
                Y = y
            });
            tlsModeCombo = new DropDownList()
            {
                X = 30,
                Y = y++,
                Width = 25,
                ReadOnly = true
            };
            tlsModeCombo.Source = new ListWrapper<string>(new ObservableCollection<string> { "None", "StartTls", "ImplicitTls" });
            contentView.Add(tlsModeCombo);

            contentView.Add(new Label
            {
                Text = "TLS Certificate:",
                X = 3,
                Y = y
            });
            tlsCertificateField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 40
            };
            contentView.Add(tlsCertificateField);

            contentView.Add(new Label
            {
                Text = "TLS Certificate Password:",
                X = 3,
                Y = y
            });
            tlsCertificatePasswordField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 30,
                Secret = true
            };
            contentView.Add(tlsCertificatePasswordField);

            secureConnectionRequiredCheck = new CheckBox
            {
                Text = "Require Secure Connection",
                X = 3,
                Y = y++
            };
            contentView.Add(secureConnectionRequiredCheck);

            y++; // Blank line

            // Authentication Settings section
            contentView.Add(new Label
            {
                Text = "═══ Authentication Settings ═══",
                X = 1,
                Y = y++,
                SchemeName = "Dialog"
            });

            authenticationRequiredCheck = new CheckBox
            {
                Text = "Authentication Required (SMTP/IMAP)",
                X = 3,
                Y = y++
            };
            contentView.Add(authenticationRequiredCheck);

            smtpAllowAnyCredentialsCheck = new CheckBox
            {
                Text = "SMTP Allow Any Credentials",
                X = 3,
                Y = y++
            };
            contentView.Add(smtpAllowAnyCredentialsCheck);

            webAuthenticationRequiredCheck = new CheckBox
            {
                Text = "Web Authentication Required",
                X = 3,
                Y = y++
            };
            contentView.Add(webAuthenticationRequiredCheck);

            y++; // Blank line

            // Storage Settings section
            contentView.Add(new Label
            {
                Text = "═══ Storage Settings ═══",
                X = 1,
                Y = y++,
                SchemeName = "Dialog"
            });

            contentView.Add(new Label
            {
                Text = "Database File:",
                X = 3,
                Y = y
            });
            databaseField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 40
            };
            contentView.Add(databaseField);

            contentView.Add(new Label
            {
                Text = "Messages to Keep:",
                X = 3,
                Y = y
            });
            messagesToKeepField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 10
            };
            contentView.Add(messagesToKeepField);

            contentView.Add(new Label
            {
                Text = "Sessions to Keep:",
                X = 3,
                Y = y
            });
            sessionsToKeepField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 10
            };
            contentView.Add(sessionsToKeepField);

            y++; // Blank line

            // Message Processing Settings section
            contentView.Add(new Label
            {
                Text = "═══ Message Processing Settings ═══",
                X = 1,
                Y = y++,
                SchemeName = "Dialog"
            });

            contentView.Add(new Label
            {
                Text = "Max Message Size (bytes):",
                X = 3,
                Y = y
            });
            maxMessageSizeField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 15
            };
            contentView.Add(maxMessageSizeField);

            disableMessageSanitisationCheck = new CheckBox
            {
                Text = "Disable Message Sanitisation",
                X = 3,
                Y = y++
            };
            contentView.Add(disableMessageSanitisationCheck);

            disableHtmlValidationCheck = new CheckBox
            {
                Text = "Disable HTML Validation",
                X = 3,
                Y = y++
            };
            contentView.Add(disableHtmlValidationCheck);

            disableHtmlCompatibilityCheckCheck = new CheckBox
            {
                Text = "Disable HTML Compatibility Check",
                X = 3,
                Y = y++
            };
            contentView.Add(disableHtmlCompatibilityCheckCheck);

            y++; // Blank line

            // Relay Settings section
            contentView.Add(new Label
            {
                Text = "═══ Relay Settings ═══",
                X = 1,
                Y = y++,
                SchemeName = "Dialog"
            });

            contentView.Add(new Label
            {
                Text = "Server:",
                X = 3,
                Y = y
            });
            relayServerField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 40
            };
            contentView.Add(relayServerField);

            contentView.Add(new Label
            {
                Text = "Port:",
                X = 3,
                Y = y
            });
            relayPortField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 10
            };
            contentView.Add(relayPortField);

            contentView.Add(new Label
            {
                Text = "TLS Mode:",
                X = 3,
                Y = y
            });
            relayTlsModeCombo = new DropDownList()
            {
                X = 30,
                Y = y++,
                Width = 25,
                ReadOnly = true
            };
            relayTlsModeCombo.Source = new ListWrapper<string>(new ObservableCollection<string> { "None", "Auto", "SslOnConnect", "StartTls", "StartTlsWhenAvailable" });
            contentView.Add(relayTlsModeCombo);

            contentView.Add(new Label
            {
                Text = "Username:",
                X = 3,
                Y = y
            });
            relayUsernameField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 30
            };
            contentView.Add(relayUsernameField);

            contentView.Add(new Label
            {
                Text = "Password:",
                X = 3,
                Y = y
            });
            relayPasswordField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 30,
                Secret = true
            };
            contentView.Add(relayPasswordField);

            contentView.Add(new Label
            {
                Text = "Sender Address:",
                X = 3,
                Y = y
            });
            relaySenderAddressField = new TextField
            {
                Text = "",
                X = 30,
                Y = y++,
                Width = 40
            };
            contentView.Add(relaySenderAddressField);

            scrollView.Add(contentView);
            Add(scrollView);

            // Load current settings
            LoadSettings();

            // Main action buttons at bottom
            var usersButton = new Button { Text = "Manage Users" };
            usersButton.OnClick(ManageUsers);
            AddButton(usersButton);

            var mailboxesButton = new Button { Text = "Manage Mailboxes" };
            mailboxesButton.OnClick(ManageMailboxes);
            AddButton(mailboxesButton);

            var saveButton = new Button { Text = "Save", IsDefault = true };
            saveButton.OnClick(SaveSettings);
            AddButton(saveButton);

            var cancelButton = new Button { Text = "Cancel" };
            cancelButton.OnClick(() => Tui.Stop());
            AddButton(cancelButton);
        }

        private void LoadSettings()
        {
            var settingsManager = new SettingsManager(host, dataDir);
            var serverOptions = settingsManager.GetServerOptions();

            // Server settings
            smtpPortField.Text = serverOptions.Port.ToString();
            hostnameField.Text = serverOptions.HostName ?? "";
            basePathField.Text = serverOptions.BasePath ?? "/";
            bindAddressField.Text = serverOptions.BindAddress ?? "";
            remoteConnectionsCheck.SetChecked(serverOptions.AllowRemoteConnections);
            disableIPv6Check.SetChecked(serverOptions.DisableIPv6);
            imapPortField.Text = serverOptions.ImapPort?.ToString() ?? "143";
            pop3PortField.Text = serverOptions.Pop3Port?.ToString() ?? "110";

            // TLS settings
            tlsModeCombo.Text = serverOptions.TlsMode.ToString();
            tlsCertificateField.Text = serverOptions.TlsCertificate ?? "";
            tlsCertificatePasswordField.Text = serverOptions.TlsCertificatePassword ?? "";
            secureConnectionRequiredCheck.SetChecked(serverOptions.SecureConnectionRequired);

            // Authentication settings
            authenticationRequiredCheck.SetChecked(serverOptions.AuthenticationRequired);
            smtpAllowAnyCredentialsCheck.SetChecked(serverOptions.SmtpAllowAnyCredentials);
            webAuthenticationRequiredCheck.SetChecked(serverOptions.WebAuthenticationRequired);

            // Storage settings
            databaseField.Text = serverOptions.Database ?? "database.db";
            messagesToKeepField.Text = serverOptions.NumberOfMessagesToKeep.ToString();
            sessionsToKeepField.Text = serverOptions.NumberOfSessionsToKeep.ToString();

            // Message processing settings
            maxMessageSizeField.Text = serverOptions.MaxMessageSize?.ToString() ?? "";
            disableMessageSanitisationCheck.SetChecked(serverOptions.DisableMessageSanitisation);
            disableHtmlValidationCheck.SetChecked(serverOptions.DisableHtmlValidation);
            disableHtmlCompatibilityCheckCheck.SetChecked(serverOptions.DisableHtmlCompatibilityCheck);

            // Relay settings
            var relayOptions = settingsManager.GetRelayOptions();
            relayServerField.Text = relayOptions.SmtpServer ?? "";
            relayPortField.Text = relayOptions.SmtpPort.ToString();
            relayTlsModeCombo.Text = relayOptions.TlsMode.ToString();
            relayUsernameField.Text = relayOptions.Login ?? "";
            relayPasswordField.Text = relayOptions.Password ?? "";
            relaySenderAddressField.Text = relayOptions.SenderAddress ?? "";
        }

        private void SaveSettings()
        {
            try
            {
                var settingsManager = new SettingsManager(host, dataDir);
                var serverOptions = settingsManager.GetServerOptions();
                var relayOptions = settingsManager.GetRelayOptions();

                // Update server options
                if (int.TryParse(smtpPortField.Text.ToString(), out int smtpPort))
                    serverOptions.Port = smtpPort;
                
                serverOptions.HostName = hostnameField.Text.ToString();
                serverOptions.BasePath = basePathField.Text.ToString();
                serverOptions.BindAddress = string.IsNullOrWhiteSpace(bindAddressField.Text.ToString()) ? null : bindAddressField.Text.ToString();
                serverOptions.AllowRemoteConnections = remoteConnectionsCheck.IsChecked();
                serverOptions.DisableIPv6 = disableIPv6Check.IsChecked();

                if (int.TryParse(imapPortField.Text.ToString(), out int imapPort))
                    serverOptions.ImapPort = imapPort;

                if (int.TryParse(pop3PortField.Text.ToString(), out int pop3Port))
                    serverOptions.Pop3Port = pop3Port;

                // TLS settings
                serverOptions.TlsMode = Enum.Parse<TlsMode>(tlsModeCombo.Text);
                serverOptions.TlsCertificate = tlsCertificateField.Text.ToString();
                serverOptions.TlsCertificatePassword = tlsCertificatePasswordField.Text.ToString();
                serverOptions.SecureConnectionRequired = secureConnectionRequiredCheck.IsChecked();

                // Authentication settings
                serverOptions.AuthenticationRequired = authenticationRequiredCheck.IsChecked();
                serverOptions.SmtpAllowAnyCredentials = smtpAllowAnyCredentialsCheck.IsChecked();
                serverOptions.WebAuthenticationRequired = webAuthenticationRequiredCheck.IsChecked();

                // Storage settings
                serverOptions.Database = databaseField.Text.ToString();
                if (int.TryParse(messagesToKeepField.Text.ToString(), out int messagesToKeep))
                    serverOptions.NumberOfMessagesToKeep = messagesToKeep;

                if (int.TryParse(sessionsToKeepField.Text.ToString(), out int sessionsToKeep))
                    serverOptions.NumberOfSessionsToKeep = sessionsToKeep;

                // Message processing settings
                if (long.TryParse(maxMessageSizeField.Text.ToString(), out long maxMessageSize))
                    serverOptions.MaxMessageSize = maxMessageSize;
                else if (string.IsNullOrWhiteSpace(maxMessageSizeField.Text.ToString()))
                    serverOptions.MaxMessageSize = null;

                serverOptions.DisableMessageSanitisation = disableMessageSanitisationCheck.IsChecked();
                serverOptions.DisableHtmlValidation = disableHtmlValidationCheck.IsChecked();
                serverOptions.DisableHtmlCompatibilityCheck = disableHtmlCompatibilityCheckCheck.IsChecked();

                // Update relay options
                relayOptions.SmtpServer = relayServerField.Text.ToString();
                if (int.TryParse(relayPortField.Text.ToString(), out int relayPort))
                    relayOptions.SmtpPort = relayPort;
                relayOptions.TlsMode = Enum.Parse<MailKit.Security.SecureSocketOptions>(relayTlsModeCombo.Text);
                relayOptions.Login = relayUsernameField.Text.ToString();
                relayOptions.Password = relayPasswordField.Text.ToString();
                relayOptions.SenderAddress = relaySenderAddressField.Text.ToString();

                // Save settings
                settingsManager.SaveSettings(serverOptions, relayOptions).Wait();

                Tui.Query("Settings Saved", 
                    "Settings have been saved successfully.\n\n" +
                    "Note: Server restart required for changes to take effect.",
                    "OK");

                Tui.Stop();
            }
            catch (Exception ex)
            {
                Tui.ErrorQuery("Error", $"Failed to save settings: {ex.Message}", "OK");
            }
        }

        private void ManageUsers()
        {
            var usersDialog = new UsersDialog(host, dataDir);
            Tui.RunModal(usersDialog);
        }

        private void ManageMailboxes()
        {
            var mailboxesDialog = new MailboxesDialog(host, dataDir);
            Tui.RunModal(mailboxesDialog);
        }
    }
}
