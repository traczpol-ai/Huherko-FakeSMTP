using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;
using Color = Terminal.Gui.Drawing.Color;

namespace Huherko.FakeSmtp.TUI
{
    /// <summary>
    /// Terminal.Gui-based TUI application that mirrors the web UI layout
    /// </summary>
    public class TerminalGuiApp
    {
        private readonly IHost host;
        private readonly string dataDir;
        private Tabs tabView;
        private View messagesView;
        private View sessionsView;
        private MessagesTab messagesTab;
        private SessionsTab sessionsTab;
        private StatusBar statusBar;
        private bool running = true;

        public TerminalGuiApp(IHost host, string dataDir)
        {
            this.host = host;
            this.dataDir = dataDir;
        }

        public void Run()
        {
            using IApplication app = Application.Create().Init();
            Tui.App = app;

            try
            {
                // Okno główne bez ramki: zakładki na całą wysokość, pasek stanu na dole.
                using var top = new Runnable
                {
                    Width = Dim.Fill(),
                    Height = Dim.Fill()
                };
                top.SetScheme(new Scheme
                {
                    Normal = new Attribute(Color.White, Color.Black),
                    Focus = new Attribute(Color.Black, Color.BrightCyan),
                    HotNormal = new Attribute(Color.BrightCyan, Color.Black),
                    HotFocus = new Attribute(Color.BrightYellow, Color.BrightCyan)
                });

                tabView = new Tabs
                {
                    X = 0,
                    Y = 0,
                    Width = Dim.Fill(),
                    Height = Dim.Fill() - 1 // miejsce na pasek stanu
                };

                messagesTab = new MessagesTab(host);
                sessionsTab = new SessionsTab(host);

                messagesView = messagesTab.GetView();
                messagesView.Title = "Messages";
                sessionsView = sessionsTab.GetView();
                sessionsView.Title = "Sessions";

                tabView.Add(messagesView, sessionsView);

                string version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;

                statusBar = new StatusBar(new[]
                {
                    new Shortcut(Key.F1, "Help", ShowHelp, ""),
                    new Shortcut(Key.F5, "Refresh", RefreshCurrentTab, ""),
                    new Shortcut(Key.F9, "Settings", ShowSettings, ""),
                    new Shortcut(Key.F10, "Quit", () =>
                    {
                        running = false;
                        app.RequestStop();
                    }, ""),
                    new Shortcut { Title = $"Huherko FakeSMTP {version}", CanFocus = false }
                });

                top.Add(tabView, statusBar);

                // Automatyczne odświeżanie co 3 s w wątku UI (zamiast osobnego wątku z MainLoop.Invoke z v1).
                app.AddTimeout(TimeSpan.FromSeconds(3), () =>
                {
                    if (running)
                    {
                        RefreshCurrentTab();
                    }

                    return running;
                });

                app.Run(top);
            }
            finally
            {
                running = false;
                Tui.App = null;
            }
        }

        private void RefreshCurrentTab()
        {
            var currentTab = tabView.Value;
            if (currentTab == messagesView)
            {
                messagesTab.Refresh();
            }
            else if (currentTab == sessionsView)
            {
                sessionsTab.Refresh();
            }
        }

        private void ShowHelp()
        {
            Tui.Query("Help",
                "Keyboard Shortcuts:\n\n" +
                "F1  - Show this help\n" +
                "F5  - Refresh current tab\n" +
                "F9  - Open settings\n" +
                "F10 - Quit application\n\n" +
                "Tab - Switch between tabs\n" +
                "Arrow keys - Navigate lists\n" +
                "Enter - View details",
                "OK");
        }


        private void ShowSettings()
        {
            var settingsDialog = new SettingsDialog(host, dataDir);
            Tui.RunModal(settingsDialog);
        }
    }
}
