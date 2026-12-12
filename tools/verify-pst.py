#!/usr/bin/env python3
"""Reads PST files written by the export tests with libpff (an independent reader) and compares them with the expected content.

Usage: verify-pst.py <directory>   (the directory holds <name>.pst and <name>.expected.json written by ExportPstTests)
"""
import hashlib
import json
import os
import sys

import pypff


def entries(item):
    result = {}
    for i in range(item.number_of_record_sets):
        record_set = item.get_record_set(i)
        for j in range(record_set.number_of_entries):
            entry = record_set.get_entry(j)
            result[entry.entry_type] = entry
    return result


def text(entry):
    return entry.data.decode("utf-16-le") if entry is not None and entry.data else ""


def read_message(message):
    props = entries(message)
    attachments = []
    for i in range(message.number_of_attachments):
        attachment = message.get_attachment(i)
        a = entries(attachment)
        data = attachment.read_buffer(attachment.size) if attachment.size else b""
        attachments.append({"name": text(a.get(0x3707)), "size": attachment.size, "sha256": hashlib.sha256(data).hexdigest()})
    body = message.plain_text_body
    html = message.html_body
    return {
        "subject": message.subject,
        "sender": message.sender_name,
        "body": body.decode("utf-8") if body else "",
        "html": html.decode("utf-8") if html else "",
        "recipients": message.recipients.number_of_recipients,
        "flags": int.from_bytes(props[0x0E07].data, "little") if 0x0E07 in props else None,
        "attachments": sorted(attachments, key=lambda a: (a["name"], a["sha256"])),
    }


def walk(folder, path, out):
    out[path] = sorted((read_message(folder.get_sub_message(i)) for i in range(folder.number_of_sub_messages)), key=lambda m: (m["subject"], m["body"]))
    for i in range(folder.number_of_sub_folders):
        child = folder.get_sub_folder(i)
        walk(child, (path + "/" if path else "") + (child.name or ""), out)


def check(directory, name):
    expected = json.load(open(os.path.join(directory, name + ".expected.json"), encoding="utf-8"))
    pst = pypff.file()
    pst.open(os.path.join(directory, name + ".pst"))
    top = pst.get_root_folder()
    actual = {}
    walk(top, "", actual)
    problems = []
    for path, messages in expected["folders"].items():
        key = "Exported messages" + ("/" + path if path else "")
        got = actual.get(key)
        if got is None:
            problems.append("missing folder " + key + " (have " + ", ".join(sorted(actual)) + ")")
            continue
        if len(got) != len(messages):
            problems.append("%s: expected %d messages, found %d" % (key, len(messages), len(got)))
            continue
        want = sorted(messages, key=lambda m: (m["subject"], m["body"]))
        for g, w in zip(got, want):
            for field in ("subject", "sender", "body", "html", "recipients", "attachments"):
                if g[field] != w[field]:
                    problems.append("%s / %s: %s differs: %r != %r" % (key, w["subject"], field, str(g[field])[:200], str(w[field])[:200]))
            if w.get("read") is not None and bool((g["flags"] or 0) & 1) != w["read"]:
                problems.append("%s / %s: read flag differs" % (key, w["subject"]))
    pst.close()
    return problems


def main():
    directory = sys.argv[1]
    names = sorted(f[:-4] for f in os.listdir(directory) if f.endswith(".pst"))
    if not names:
        print("No PST samples found in " + directory)
        return 1
    failed = False
    for name in names:
        problems = check(directory, name)
        print("%s: %s" % (name, "OK" if not problems else "FAILED"))
        for p in problems[:20]:
            print("   " + p)
        failed = failed or bool(problems)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
