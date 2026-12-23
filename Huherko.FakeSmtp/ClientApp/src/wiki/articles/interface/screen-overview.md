---
title: The screen at a glance
summary: Header, tabs, message list and message view, and where every function is.
order: 10
keywords: overview, layout, header, tabs, ekran, interfejs, nagłówek, zakładki
related: navigation, message-list, read-messages, settings-dialog
features: UI.navigation, UI.user_role_view, UI.responsive
---
![Message list with the folder tree](wiki/messages.png)

## Header

From left to right:

| Element | Meaning |
| --- | --- |
| Logo or name | opens the start page of this instance; an administrator can [replace it](wiki:branding) |
| Version | the installed version |
| Sun or moon | switches between the light and the dark theme |
| Connection button | visible only while the live connection is lost; click it to connect again |
| SMTP server status | "SMTP server listening on port ..." or the reason why it does not run; an administrator stops and starts the server with a click |
| **External relay: ON / OFF** | administrators only; opens Settings. Red means that mail may leave the server |
| Gear | administrators only; opens [Settings](wiki:settings-dialog) |
| Three dots | the [user menu](wiki:navigation#user-menu) |

## Tabs

| Tab | Visible to | Content |
| --- | --- | --- |
| **Messages** | everybody | [message list](wiki:message-list) on the left, [selected message](wiki:read-messages) on the right |
| **Access** | administrators | [Users](wiki:users), [User groups](wiki:user-groups), [Object groups](wiki:object-groups) |
| **Monitoring** | administrators | [Sessions](wiki:sessions), [Server Log](wiki:server-log), [Audit](wiki:audit-log), [Read log](wiki:read-log), [Diagnostics](wiki:diagnostics-screen) |
| **Wiki** | everybody | this documentation |
| **API browser** | everybody | [tool to try the REST API](wiki:api-browser) |

Drag the border between the list and the message to change the widths. The browser remembers the position.

## What a user and an administrator see

A person with the role User sees only messages inside the [access rules](wiki:access-rules) and has no menus for administration. A button that is missing or grey usually means a missing permission; [Users](wiki:users#permissions) explains them.
