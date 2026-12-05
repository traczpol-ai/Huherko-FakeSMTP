using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Hosting;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.TUI
{
    /// <summary>
    /// Dialog for managing SMTP users
    /// </summary>
    public class UsersDialog : Dialog
    {
        private readonly IHost host;
        private readonly string dataDir;
        private ListView userListView;
        private SettingsManager settingsManager;

        public UsersDialog(IHost host, string dataDir)
        {
            Title = "Manage Users";
            Width = 60;
            Height = 20;
            this.host = host;
            this.dataDir = dataDir;
            this.settingsManager = new SettingsManager(host, dataDir);
            CreateUI();
        }

        private void CreateUI()
        {
            userListView = new ListView()
            {
                X = 1,
                Y = 1,
                Width = Dim.Fill() - 2,
                Height = Dim.Fill() - 6
            };
            Add(userListView);

            var addButton = new Button
            {
                Text = "Add User",
                X = 1,
                Y = Pos.Bottom(userListView) + 1
            };
            addButton.OnClick(AddUser);
            Add(addButton);

            var removeButton = new Button
            {
                Text = "Remove",
                X = Pos.Right(addButton) + 2,
                Y = Pos.Bottom(userListView) + 1
            };
            removeButton.OnClick(RemoveUser);
            Add(removeButton);

            var closeButton = new Button { Text = "Close" };
            closeButton.OnClick(() => Tui.Stop());
            AddButton(closeButton);

            RefreshList();
        }

        private void RefreshList()
        {
            var serverOptions = settingsManager.GetServerOptions();
            var users = serverOptions.Users?.Select(u => u.Username).ToList() ?? new System.Collections.Generic.List<string>();
            userListView.SetList(users);
        }

        private void AddUser()
        {
            var usernameField = new TextField { Text = "", X = 15, Y = 1, Width = 30 };
            var passwordField = new TextField { Text = "", X = 15, Y = 3, Width = 30, Secret = true };

            var dialog = Tui.Dialog("Add User", 50, 10);
            dialog.Add(new Label { Text = "Username:", X = 1, Y = 1 });
            dialog.Add(usernameField);
            dialog.Add(new Label { Text = "Password:", X = 1, Y = 3 });
            dialog.Add(passwordField);

            var okButton = new Button { Text = "OK", IsDefault = true };
            okButton.OnClick(() =>
            {
                var username = usernameField.Text.ToString();
                var password = passwordField.Text.ToString();

                if (!string.IsNullOrWhiteSpace(username) && !string.IsNullOrWhiteSpace(password))
                {
                    var serverOptions = settingsManager.GetServerOptions();
                    var usersList = serverOptions.Users?.ToList() ?? new List<UserOptions>();
                    
                    usersList.Add(new UserOptions
                    {
                        Username = username,
                        Password = password
                    });

                    serverOptions.Users = usersList.ToArray();
                    settingsManager.SaveSettings(serverOptions, settingsManager.GetRelayOptions()).Wait();
                    RefreshList();
                    Tui.Stop();
                }
                else
                {
                    Tui.ErrorQuery("Error", "Username and password are required", "OK");
                }
            });
            dialog.AddButton(okButton);

            var cancelButton = Tui.Button("Cancel");
            cancelButton.OnClick(() => Tui.Stop());
            dialog.AddButton(cancelButton);

            Tui.RunModal(dialog);
        }

        private void RemoveUser()
        {
            if (userListView.SelectedIndex() >= 0)
            {
                var serverOptions = settingsManager.GetServerOptions();
                if (serverOptions.Users != null && userListView.SelectedIndex() < serverOptions.Users.Length)
                {
                    var username = serverOptions.Users[userListView.SelectedIndex()].Username;
                    var result = Tui.Query("Remove User",
                        $"Remove user '{username}'?",
                        "Yes", "No");

                    if (result == 0)
                    {
                        var usersList = serverOptions.Users.ToList();
                        usersList.RemoveAt(userListView.SelectedIndex());
                        serverOptions.Users = usersList.ToArray();
                        settingsManager.SaveSettings(serverOptions, settingsManager.GetRelayOptions()).Wait();
                        RefreshList();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Dialog for managing mailboxes
    /// </summary>
    public class MailboxesDialog : Dialog
    {
        private readonly IHost host;
        private readonly string dataDir;
        private ListView mailboxListView;
        private SettingsManager settingsManager;

        public MailboxesDialog(IHost host, string dataDir)
        {
            Title = "Manage Mailboxes";
            Width = 60;
            Height = 20;
            this.host = host;
            this.dataDir = dataDir;
            this.settingsManager = new SettingsManager(host, dataDir);
            CreateUI();
        }

        private void CreateUI()
        {
            mailboxListView = new ListView()
            {
                X = 1,
                Y = 1,
                Width = Dim.Fill() - 2,
                Height = Dim.Fill() - 6
            };
            Add(mailboxListView);

            var addButton = new Button
            {
                Text = "Add Mailbox",
                X = 1,
                Y = Pos.Bottom(mailboxListView) + 1
            };
            addButton.OnClick(AddMailbox);
            Add(addButton);

            var removeButton = new Button
            {
                Text = "Remove",
                X = Pos.Right(addButton) + 2,
                Y = Pos.Bottom(mailboxListView) + 1
            };
            removeButton.OnClick(RemoveMailbox);
            Add(removeButton);

            var closeButton = new Button { Text = "Close" };
            closeButton.OnClick(() => Tui.Stop());
            AddButton(closeButton);

            RefreshList();
        }

        private void RefreshList()
        {
            var serverOptions = settingsManager.GetServerOptions();
            var mailboxes = serverOptions.Mailboxes?.Select(m => $"{m.Name} ({m.Recipients})").ToList() 
                ?? new System.Collections.Generic.List<string>();
            mailboxListView.SetList(mailboxes);
        }

        private void AddMailbox()
        {
            var nameField = new TextField { Text = "", X = 20, Y = 1, Width = 30 };
            var patternField = new TextField { Text = "", X = 20, Y = 3, Width = 30 };

            var dialog = Tui.Dialog("Add Mailbox", 55, 10);
            dialog.Add(new Label { Text = "Mailbox Name:", X = 1, Y = 1 });
            dialog.Add(nameField);
            dialog.Add(new Label { Text = "Recipient Pattern:", X = 1, Y = 3 });
            dialog.Add(patternField);

            var okButton = new Button { Text = "OK", IsDefault = true };
            okButton.OnClick(() =>
            {
                var name = nameField.Text.ToString();
                var pattern = patternField.Text.ToString();

                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(pattern))
                {
                    var serverOptions = settingsManager.GetServerOptions();
                    var mailboxesList = serverOptions.Mailboxes?.ToList() ?? new List<MailboxOptions>();
                    
                    mailboxesList.Add(new MailboxOptions
                    {
                        Name = name,
                        Recipients = pattern
                    });

                    serverOptions.Mailboxes = mailboxesList.ToArray();

                    settingsManager.SaveSettings(serverOptions, settingsManager.GetRelayOptions()).Wait();
                    RefreshList();
                    Tui.Stop();
                }
                else
                {
                    Tui.ErrorQuery("Error", "Name and pattern are required", "OK");
                }
            });
            dialog.AddButton(okButton);

            var cancelButton = Tui.Button("Cancel");
            cancelButton.OnClick(() => Tui.Stop());
            dialog.AddButton(cancelButton);

            Tui.RunModal(dialog);
        }

        private void RemoveMailbox()
        {
            if (mailboxListView.SelectedIndex() >= 0)
            {
                var serverOptions = settingsManager.GetServerOptions();
                if (serverOptions.Mailboxes != null && mailboxListView.SelectedIndex() < serverOptions.Mailboxes.Length)
                {
                    var mailbox = serverOptions.Mailboxes[mailboxListView.SelectedIndex()];
                    var result = Tui.Query("Remove Mailbox",
                        $"Remove mailbox '{mailbox.Name}'?",
                        "Yes", "No");

                    if (result == 0)
                    {
                        var mailboxesList = serverOptions.Mailboxes.ToList();
                        mailboxesList.RemoveAt(mailboxListView.SelectedIndex());
                        serverOptions.Mailboxes = mailboxesList.ToArray();
                        settingsManager.SaveSettings(serverOptions, settingsManager.GetRelayOptions()).Wait();
                        RefreshList();
                    }
                }
            }
        }
    }
}
