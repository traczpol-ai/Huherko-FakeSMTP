---
title: Frequently asked questions
summary: Short answers with links to the details.
order: 10
keywords: faq, questions, pytania, odpowiedzi, najczęstsze
related: troubleshooting, what-is, capabilities
---
## General

### Does the server deliver mail to real people?

No. It keeps every message. Only an administrator can switch on the [relay](wiki:relay), and only messages that match a [relay rule](wiki:relay-rules) leave.

### Is it free?

Yes. The licence is BSD 3-Clause.

### Is it a replacement for a real mail server?

No. It has no spam filter, no delivery queue for the internet and no real mailboxes for your domain.

### How does it differ from smtp4dev?

It is a fork with accounts, access rules, groups, relay rules, exports, audit and a Windows installer. See [Capabilities](wiki:capabilities).

## Receive

### Which address do I use as the recipient?

Any address. The domain does not have to exist.

### Why does my application get "connection refused"?

Usually the port is wrong or another program uses it. Follow [Troubleshooting](wiki:troubleshooting#a-message-does-not-arrive).

### Can I use a port other than 25?

Yes, for example 2525. See [SMTP server](wiki:smtp-server#change-the-port).

### Can I test errors?

Yes. [Expressions](wiki:smtp-expressions#example) refuse, delay or break connections.

### How long are messages kept?

Forever, until you set a [retention](wiki:retention).

## Accounts

### Why does a new user see nothing?

The user needs [access rules](wiki:access-rules).

### I forgot the password of the only administrator.

Run `--reset-admin-password` on the server, see [Command line](wiki:command-line#commands).

### Can people sign in with Microsoft?

Yes, with [Microsoft Entra ID](wiki:entra-id).

### Is there multi-factor authentication?

Yes, with [passkeys](wiki:passkeys) for local users, or through Microsoft.

## Panel

### How do I open the panel from another computer?

Set the address and use HTTPS, see [HTTPS for the panel](wiki:panel-https).

### Why are images missing in a message?

Images from the internet are blocked. Images inside the message are shown.

### Does the panel work on a phone?

Yes, it adapts to narrow screens. Tables may scroll sideways.

### Can I have the panel in Polish?

No. The panel and this Wiki are in English. The search also understands many Polish words.

## Data

### Where are my messages?

In the file `database.db` of the [data directory](wiki:data-directory).

### What happens when I uninstall the program?

The Windows installer **deletes all data** unless you choose to keep them. See [Uninstall](wiki:uninstall).

### Can I open an export in Outlook?

MSG and PST files are made for it, but the project has not tested them in Outlook. See [Export formats](wiki:export-formats).

### Can several servers share one database?

No. Each server needs its own data directory.

## Automation

### How do I check a message in a test?

Create an [API token](wiki:api-tokens) and use the example [Wait for a message](wiki:api-overview#wait-for-a-message-in-a-test).

### Can I run it in a build pipeline without accounts?

Yes: with `--delivertostdout` the program writes messages to standard output and can end by itself. See [Capture to standard output](wiki:capture-to-stdout).
