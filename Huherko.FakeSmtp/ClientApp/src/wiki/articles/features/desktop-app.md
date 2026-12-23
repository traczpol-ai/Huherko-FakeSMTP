---
title: Desktop app for Windows
summary: The program in its own window with an icon in the notification area.
order: 90
keywords: desktop, tray, windows, notification area, ikona, zasobnik, aplikacja okienkowa
related: install-windows-msi, other-settings
features: WIN.desktop_app
where: program Huherko.FakeSmtp.Desktop
access: the person at the computer
requires: Windows with WebView2
status: not-verified
statusNote: The desktop app is built from the source code but is not part of the releases, and it was not tested with several accounts.
---
The desktop app starts the server and shows the panel in a window. It is meant for one developer on one computer. For a shared server use the [Windows service](wiki:install-windows-msi).

## Step by step

1. Build the project `Huherko.FakeSmtp.Desktop` on Windows, see [Build](wiki:build).
2. Start the program. A window with the panel opens.
3. Create the first administrator and sign in as in the browser.
4. Close the window to end the program and the server.

## Options and defaults

| Setting | Default | Meaning |
| --- | --- | --- |
| Settings, Desktop, "Minimise to system notification tray icon" (`DesktopOptions:MinimiseToTrayIcon`) | off | a minimised window becomes an icon in the notification area; a click opens it again |

The app always listens on `localhost`, and it chooses the port of the panel by itself. The setting [`Urls`](wiki:server-settings#web-panel-and-api) has no effect.

## Example

Minimise the window during work. The SMTP server keeps receiving mail, and a click on the icon opens the panel.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| A window "Fatal Error" opens | the text names the cause, for example a port that is in use |
| The window stays empty | install the WebView2 runtime of Microsoft Edge |

## Limitations

It runs only while the person is signed in to Windows, and there is no installer for it.

## Security

The same accounts and rights apply as in the browser.
