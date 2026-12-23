---
title: Appearance and personal options
summary: Dark mode, light themes, page size, automatic opening and notifications.
order: 40
keywords: dark mode, theme, cream, white, page size, notifications, tryb ciemny, motyw, wygląd, powiadomienia
related: settings-dialog, read-messages, branding, message-list
features: UI.theme_toggle
where: sun or moon in the header; Settings, User Settings
access: everybody; the tab User Settings only for administrators
requires: nothing
status: verified
---
These options belong to your browser, not to the server. Another browser or another person keeps its own values.

## Step by step

1. Click the sun or the moon in the header to change between light and dark.
2. An administrator finds the other options in Settings, **User Settings**.
3. Press **Save**. The page changes at once.

## Options and defaults

| Option | Values | Default | Setting on the server |
| --- | --- | --- | --- |
| Page size | number of messages on a page | 30 | `ClientOptions:PageSize` |
| Auto view new messages as they arrive | on, off | off | `ClientOptions:AutoViewNewMessages` |
| Dark mode | Follow system, Dark, Light | Follow system | `ClientOptions:DarkMode` |
| Light theme | Cream, White | Cream | none, browser only |
| Invert message preview colours in dark mode | on, off | on | `ClientOptions:InvertPreviewInDarkMode` |

The server settings are only the starting values for a new browser. A value that was saved in the browser wins.

**Auto view new messages** opens every new message by itself. It is useful on a screen that only watches the mail of a test run.

## Desktop notifications

The browser can show a notification when new mail arrives. It asks for your permission; you can change the answer in the settings of the browser. A click on the notification opens the newest message.

## Example

To give every new browser a page size of 100, set the environment variable `ClientOptions__PageSize=100` and restart the server.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| Colours in the message look wrong in dark mode | switch off **Invert colours** above the message, or choose **Light** in the [preview](wiki:read-messages#preview-toolbar) |
| The option is lost after some time | the browser deletes its site data, for example in a private window |
| No notifications | allow them for this address; most browsers permit them only over HTTPS or on `localhost` |

## Limitations

- A user without administrator rights changes only the theme and the switch "Invert colours"; the other values come from the server.
- The language of the program is English only.

## Security

The options are in the local storage of the browser and contain no messages or passwords.
