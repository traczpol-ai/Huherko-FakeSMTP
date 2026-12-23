---
title: Branding: own name and logo
summary: Give this instance its own name and logo.
order: 70
admin: true
keywords: branding, logo, name, svg, nazwa, marka, wygląd
related: appearance, data-directory
features: UI.branding_form
where: Settings, Branding
access: Administrator, only in the browser
requires: a writable data directory
status: verified
---
Your own name and logo help people to tell several instances apart, for example test and training.

![Branding](wiki/branding.png)

## Step by step

1. Open Settings, **Branding**.
2. Type the **Instance name** and press **Save name**.
3. Press **Upload logo** and choose a file.
4. The header, the sign-in page, the browser tab, notifications and the About window change at once for everybody.

**Remove logo** takes away only the logo. **Restore default branding** removes both.

![Sign-in page with an own name](wiki/branding-login.png)

## Options and defaults

| Option | Values | Default |
| --- | --- | --- |
| Instance name | 1 to 60 characters, without `<`, `>` and control characters | Huherko FakeSMTP |
| Logo | PNG, JPEG or SVG, at most 512 KB; PNG at most 4096 pixels on each side | logo of the program |

## Example

The name "Mail test, project Alpha" without a logo shows this text in the header instead of the logo.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The file is refused | the type is decided by the content, not by the name; export it again as PNG |
| The SVG looks different | scripts, styles, images and external links are removed for safety; convert the drawing to simple paths |
| "This instance keeps its settings read-only" | the data directory is not writable |

## Limitations

The colours cannot be changed. The reference to smtp4dev, the licence and the version always stay visible.

## Security

The name and the logo are public, because the sign-in page needs them: do not put confidential information there. API tokens cannot change the branding. The files are in the folder `branding` of the data directory. Events: `settings.branding.*`.
