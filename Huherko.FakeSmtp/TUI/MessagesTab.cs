using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using TextEditor = Terminal.Gui.Editor.Editor;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;

namespace Huherko.FakeSmtp.TUI
{
    /// <summary>
    /// Messages tab with split view: message list on left, details on right
    /// </summary>
    public class MessagesTab
    {
        private readonly IHost host;
        private View container;
        private TableView messageTableView;
        private View detailsPanel;
        private TextEditor overviewBodyTextView;
        private TableView headersTableView;
        private TextEditor rawTextView;
        private ListView partsListView;
        private ListView attachmentsListView;
        private Label statusLabel;
        private TextField searchField;
        private List<Message> messages = new List<Message>();
        private List<Message> filteredMessages = new List<Message>();
        private Message selectedMessage;
        private string searchFilter = string.Empty;
        private int lastSelectedRow = -1;

        public MessagesTab(IHost host)
        {
            this.host = host;
            CreateUI();
        }

        private void CreateUI()
        {
            // Main container (no frame)
            container = new View()
            {
                X = 0,
                Y = 0,
                Width = Dim.Fill(),
                Height = Dim.Fill()
            };

            // Status label at top
            statusLabel = new Label
            {
                Text = "Loading messages...",
                X = 0,
                Y = 0,
                Width = Dim.Fill()
            };
            
            container.Add(statusLabel);

            // Left panel - Message table (40% width) - no frame
            messageTableView = new TableView()
            {
                X = 0,
                Y = 1,
                Width = Dim.Percent(40),
                Height = Dim.Fill() - 4,
                FullRowSelect = true
            };

            // Setup table columns
            var table = new DataTable();
            table.Columns.Add("Unread", typeof(string)); // Unread indicator
            table.Columns.Add("Date", typeof(string));
            table.Columns.Add("From", typeof(string));
            table.Columns.Add("Subject", typeof(string));
            messageTableView.SetTable(table);
            
            messageTableView.OnSelectedRowChanged(OnMessageSelected);
            messageTableView.OnDeleteKey(DeleteSelected);

            container.Add(messageTableView);

            // Search box below the list
            var searchLabel = new Label
            {
                Text = "Search:",
                X = 0,
                Y = Pos.Bottom(messageTableView)
            };
            
            searchField = new TextField
            {
                Text = "",
                X = Pos.Right(searchLabel) + 1,
                Y = Pos.Bottom(messageTableView),
                Width = Dim.Fill() - 10
            };
            searchField.TextChanged += (_, _) => ApplyFilter();

            container.Add(searchLabel, searchField);

            // Action buttons below search
            var deleteButton = new Button
            {
                Text = "Delete",
                X = 0,
                Y = Pos.Bottom(searchField)
            };
            deleteButton.OnClick(() => DeleteSelected());

            var deleteAllButton = new Button
            {
                Text = "Delete All",
                X = Pos.Right(deleteButton) + 1,
                Y = Pos.Bottom(searchField)
            };
            deleteAllButton.OnClick(() => DeleteAll());
            
            var composeButton = new Button
            {
                Text = "Compose",
                X = Pos.Right(deleteAllButton) + 1,
                Y = Pos.Bottom(searchField)
            };
            composeButton.OnClick(() => ComposeMessage());

            container.Add(deleteButton, deleteAllButton, composeButton);

            // Right panel - Message details (60% width) - no frame
            detailsPanel = new View()
            {
                X = Pos.Right(messageTableView) + 1,
                Y = 1,
                Width = Dim.Fill(),
                Height = Dim.Fill() - 1
            };

            var tabView = new Tabs()
            {
                X = 0,
                Y = 0,
                Width = Dim.Fill(),
                Height = Dim.Fill()
            };

            // Overview/Body combined tab
            var overviewBodyView = CreateOverviewBodyView();
            overviewBodyView.Title = "Message";
            tabView.Add(overviewBodyView);

            // Headers tab (table view)
            var headersView = CreateHeadersTableView();
            headersView.Title = "Headers";
            tabView.Add(headersView);

            // Parts tab
            var partsView = CreatePartsView();
            partsView.Title = "Parts";
            tabView.Add(partsView);

            // Attachments tab
            var attachmentsView = CreateAttachmentsView();
            attachmentsView.Title = "Attachments";
            tabView.Add(attachmentsView);

            // Raw tab
            var rawView = CreateRawView();
            rawView.Title = "Raw Source";
            tabView.Add(rawView);

            detailsPanel.Add(tabView);
            container.Add(detailsPanel);

            // Load initial data
            Refresh();
        }

        private View CreateOverviewBodyView()
        {
            overviewBodyTextView = new TextEditor()
            {
                X = 0,
                Y = 0,
                Width = Dim.Fill(),
                Height = Dim.Fill(),
                ReadOnly = true,
                WordWrap = true
            };
            return overviewBodyTextView;
        }

        private View CreateHeadersTableView()
        {
            headersTableView = new TableView()
            {
                X = 0,
                Y = 0,
                Width = Dim.Fill(),
                Height = Dim.Fill()
            };
            
            var table = new DataTable();
            table.Columns.Add("Header");
            table.Columns.Add("Value");
            headersTableView.SetTable(table);
            
            return headersTableView;
        }

        private View CreatePartsView()
        {
            partsListView = new ListView()
            {
                X = 0,
                Y = 0,
                Width = Dim.Fill(),
                Height = Dim.Fill()
            };
            return partsListView;
        }

        private View CreateAttachmentsView()
        {
            var view = new View()
            {
                X = 0,
                Y = 0,
                Width = Dim.Fill(),
                Height = Dim.Fill()
            };

            attachmentsListView = new ListView()
            {
                X = 0,
                Y = 0,
                Width = Dim.Fill(),
                Height = Dim.Fill() - 2
            };
            
            var saveButton = new Button
            {
                Text = "Save Selected",
                X = 0,
                Y = Pos.Bottom(attachmentsListView)
            };
            saveButton.OnClick(() => SaveAttachment());
            
            view.Add(attachmentsListView, saveButton);
            return view;
        }

        private View CreateRawView()
        {
            rawTextView = new TextEditor()
            {
                X = 0,
                Y = 0,
                Width = Dim.Fill(),
                Height = Dim.Fill(),
                ReadOnly = true,
                WordWrap = false
            };
            return rawTextView;
        }

        public View GetView()
        {
            return container;
        }

        public void Refresh()
        {
            // Save current selection
            if (messageTableView.Table != null && messageTableView.SelectedRow() >= 0)
            {
                lastSelectedRow = messageTableView.SelectedRow();
            }
            
            var dbContext = host.Services.GetRequiredService<FakeSmtpDbContext>();
            messages = dbContext.Messages
                .AsNoTracking()
                .OrderByDescending(m => m.ReceivedDate)
                .Take(100)
                .ToList();

            ApplyFilter();
        }
        
        private void ApplyFilter()
        {
            searchFilter = searchField?.Text?.ToString() ?? string.Empty;
            
            if (string.IsNullOrWhiteSpace(searchFilter))
            {
                filteredMessages = messages;
            }
            else
            {
                filteredMessages = messages.Where(m =>
                    (m.From != null && m.From.Contains(searchFilter, StringComparison.OrdinalIgnoreCase)) ||
                    (m.To != null && m.To.Contains(searchFilter, StringComparison.OrdinalIgnoreCase)) ||
                    (m.Subject != null && m.Subject.Contains(searchFilter, StringComparison.OrdinalIgnoreCase))
                ).ToList();
            }

            var table = new DataTable();
            table.Columns.Add(" ", typeof(string)); // Unread indicator
            table.Columns.Add("Date", typeof(string));
            table.Columns.Add("From", typeof(string));
            table.Columns.Add("Subject", typeof(string));

            foreach (var message in filteredMessages)
            {
                table.Rows.Add(
                    message.IsUnread ? "*" : " ",
                    message.ReceivedDate.ToString("yyyy-MM-dd HH:mm"),
                    TruncateString(message.From ?? "", 20),
                    TruncateString(message.Subject ?? "", 35)
                );
            }

            messageTableView.SetTable(table);
            
            statusLabel.Text = $"Messages: {filteredMessages.Count}/{messages.Count}";
            
            // Restore selection if possible
            if (lastSelectedRow >= 0 && lastSelectedRow < filteredMessages.Count)
            {
                messageTableView.SelectRow(lastSelectedRow);
            }
        }

        private void OnMessageSelected(int row)
        {
            if (row >= 0 && row < filteredMessages.Count)
            {
                lastSelectedRow = row;
                var message = filteredMessages[row];
                if (selectedMessage != null && selectedMessage.Id == message.Id)
                {
                    // Automatyczne odświeżanie przywraca ten sam wiersz: nie przerysowuj szczegółów.
                    return;
                }
                selectedMessage = message;
                ShowMessageDetails();
            }
        }

        private void ShowMessageDetails()
        {
            if (selectedMessage == null) return;

            try
            {
                // Combined Overview and Body (compact overview)
                var details = $"From: {selectedMessage.From}  |  To: {selectedMessage.To}  |  Date: {selectedMessage.ReceivedDate:yyyy-MM-dd HH:mm}\n" +
                             $"Subject: {selectedMessage.Subject}\n" +
                             $"Size: {selectedMessage.Data?.Length ?? 0}b | Attachments: {selectedMessage.AttachmentCount} | Unread: {(selectedMessage.IsUnread ? "Yes" : "No")}\n" +
                             $"{new string('-', 80)}\n\n";
                
                // Append body
                if (!string.IsNullOrEmpty(selectedMessage.BodyText))
                {
                    details += selectedMessage.BodyText;
                }
                else if (selectedMessage.Data != null)
                {
                    try
                    {
                        var messageText = System.Text.Encoding.UTF8.GetString(selectedMessage.Data);
                        var bodyStart = messageText.IndexOf("\r\n\r\n");
                        if (bodyStart > 0)
                        {
                            details += messageText.Substring(bodyStart + 4);
                        }
                        else
                        {
                            details += messageText;
                        }
                    }
                    catch
                    {
                        details += "[Unable to decode message body]";
                    }
                }
                else
                {
                    details += "[No body content]";
                }
                
                overviewBodyTextView.Text = details;

                // Headers tab - use table view
                var table = new DataTable();
                table.Columns.Add("Header");
                table.Columns.Add("Value");
                
                if (selectedMessage.Data != null)
                {
                    try
                    {
                        var messageText = System.Text.Encoding.UTF8.GetString(selectedMessage.Data);
                        var headerEnd = messageText.IndexOf("\r\n\r\n");
                        if (headerEnd > 0)
                        {
                            var headersText = messageText.Substring(0, headerEnd);
                            var headerLines = headersText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                            
                            foreach (var line in headerLines)
                            {
                                var colonIndex = line.IndexOf(':');
                                if (colonIndex > 0)
                                {
                                    var headerName = line.Substring(0, colonIndex).Trim();
                                    var headerValue = line.Substring(colonIndex + 1).Trim();
                                    table.Rows.Add(headerName, headerValue);
                                }
                            }
                        }
                    }
                    catch
                    {
                        table.Rows.Add("Error", "Failed to parse headers");
                    }
                }
                headersTableView.SetTable(table);

                // Parts list
                var partsList = new List<string>();
                if (selectedMessage.MimeParseError != null)
                {
                    partsList.Add($"MIME Parse Error: {selectedMessage.MimeParseError}");
                }
                // Add basic parts info from content type if available
                if (selectedMessage.Data != null)
                {
                    try
                    {
                        var messageText = System.Text.Encoding.UTF8.GetString(selectedMessage.Data);
                        if (messageText.Contains("Content-Type:"))
                        {
                            partsList.Add("Message structure (from headers):");
                            var lines = messageText.Split('\n');
                            foreach (var line in lines.Take(50))
                            {
                                if (line.Contains("Content-Type:") || line.Contains("Content-Transfer-Encoding:"))
                                {
                                    partsList.Add("  " + line.Trim());
                                }
                            }
                        }
                    }
                    catch { }
                }
                if (partsList.Count == 0)
                {
                    partsList.Add("No MIME parts information available");
                }
                partsListView.SetList(partsList);

                // Attachments list
                var attachmentsList = new List<string>();
                if (selectedMessage.AttachmentCount > 0)
                {
                    // Try to extract attachment info from message
                    if (selectedMessage.Data != null)
                    {
                        try
                        {
                            var messageText = System.Text.Encoding.UTF8.GetString(selectedMessage.Data);
                            var lines = messageText.Split('\n');
                            for (int i = 0; i < lines.Length; i++)
                            {
                                if (lines[i].Contains("Content-Disposition:") && lines[i].Contains("attachment"))
                                {
                                    // Look for filename
                                    var filenameLine = lines[i];
                                    var filenameIndex = filenameLine.IndexOf("filename=");
                                    if (filenameIndex >= 0)
                                    {
                                        var filename = filenameLine.Substring(filenameIndex + 9).Trim().Trim('"', ';');
                                        attachmentsList.Add(filename);
                                    }
                                    else
                                    {
                                        attachmentsList.Add($"Attachment {attachmentsList.Count + 1}");
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                    
                    if (attachmentsList.Count == 0)
                    {
                        for (int i = 0; i < selectedMessage.AttachmentCount; i++)
                        {
                            attachmentsList.Add($"Attachment {i + 1}");
                        }
                    }
                }
                else
                {
                    attachmentsList.Add("No attachments");
                }
                attachmentsListView.SetList(attachmentsList);

                // Raw source tab
                if (selectedMessage.Data != null)
                {
                    rawTextView.Text = System.Text.Encoding.UTF8.GetString(selectedMessage.Data);
                }
                else
                {
                    rawTextView.Text = "[No raw data available]";
                }
            }
            catch (Exception ex)
            {
                overviewBodyTextView.Text = $"Error loading message details: {ex.Message}";
            }
        }

        private void SaveAttachment()
        {
            if (selectedMessage == null || selectedMessage.AttachmentCount == 0) return;
            
            Tui.Query("Save Attachment", 
                "Attachment saving functionality requires access to the message repository.\n\n" +
                "Currently only viewing is supported in TUI mode.\n" +
                "Please use the web UI to save attachments.", 
                "OK");
        }

        private void DeleteSelected()
        {
            if (selectedMessage != null)
            {
                var result = Tui.Query("Delete Message", 
                    $"Delete message '{selectedMessage.Subject}'?", 
                    "Yes", "No");
                
                if (result == 0) // Yes
                {
                    var messagesRepo = host.Services.GetRequiredService<IMessagesRepository>();
                    messagesRepo.DeleteMessage(selectedMessage.Id).Wait();
                    Refresh();
                }
            }
        }

        private void DeleteAll()
        {
            var result = Tui.Query("Delete All Messages", 
                "Delete ALL messages? This cannot be undone.", 
                "Yes", "No");
            
            if (result == 0) // Yes
            {
                var messagesRepo = host.Services.GetRequiredService<IMessagesRepository>();
                var dbContext = host.Services.GetRequiredService<FakeSmtpDbContext>();
                DeleteAllMessages(messagesRepo, dbContext.Mailboxes.Select(m => m.Name).ToList()).Wait();
                Refresh();
            }
        }

        /// <summary>Empties every mailbox, as the question says; only the first one used to be emptied (S11-023).</summary>
        internal static async Task DeleteAllMessages(IMessagesRepository repository, IEnumerable<string> mailboxNames)
        {
            foreach (string name in mailboxNames)
            {
                await repository.DeleteAllMessages(name);
            }
        }

        private void ComposeMessage()
        {
            var fromLabel = new Label { Text = "From:", X = 1, Y = 1 };
            var fromField = new TextField
            {
                Text = "test@example.com",
                X = 8,
                Y = 1,
                Width = Dim.Fill() - 2
            };
            
            var toLabel = new Label { Text = "To:", X = 1, Y = 3 };
            var toField = new TextField
            {
                Text = "",
                X = 8,
                Y = 3,
                Width = Dim.Fill() - 2
            };
            
            var subjectLabel = new Label { Text = "Subject:", X = 1, Y = 5 };
            var subjectField = new TextField
            {
                Text = "",
                X = 8,
                Y = 5,
                Width = Dim.Fill() - 2
            };
            
            var bodyLabel = new Label { Text = "Body:", X = 1, Y = 7 };
            var bodyView = new TextEditor()
            {
                X = 8,
                Y = 7,
                Width = Dim.Fill() - 2,
                Height = Dim.Fill() - 10
            };

            var dialog = Tui.Dialog("Compose Message", 80, 25);
            dialog.Add(fromLabel, fromField, toLabel, toField, subjectLabel, subjectField, bodyLabel, bodyView);

            var sendButton = Tui.Button("Send");
            sendButton.OnClick(() => {
                try
                {
                    var server = host.Services.GetRequiredService<IFakeSmtpServer>();
                    var headers = new Dictionary<string, string>();
                    
                    server.Send(
                        headers,
                        new[] { toField.Text.ToString() },
                        Array.Empty<string>(),
                        fromField.Text.ToString(),
                        new[] { toField.Text.ToString() },
                        subjectField.Text.ToString(),
                        bodyView.Text.ToString()
                    );
                    
                    Tui.Stop();
                    Tui.Query("Success", "Message sent successfully!", "OK");
                    Refresh();
                }
                catch (Exception ex)
                {
                    Tui.ErrorQuery("Error", $"Failed to send message: {ex.Message}", "OK");
                }
            });

            var cancelButton = Tui.Button("Cancel");
            cancelButton.OnClick(() => Tui.Stop());

            dialog.AddButton(sendButton);
            dialog.AddButton(cancelButton);

            Tui.RunModal(dialog);
        }

        private string TruncateString(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Length <= maxLength ? value : value.Substring(0, maxLength - 3) + "...";
        }
    }
}
