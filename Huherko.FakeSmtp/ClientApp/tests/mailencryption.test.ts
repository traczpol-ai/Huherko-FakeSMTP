import test from "node:test";
import assert from "node:assert/strict";
import { acceptsClearTextPasswords, encryptionRiskText, protocolsLosingEncryption } from "../src/components/utils/mailEncryption.ts";

const safe = { imapTlsMode: "StartTls", imapSecureConnectionRequired: true, pop3TlsMode: "StartTls", pop3SecureConnectionRequired: true };

test("a password can travel in clear text only without TLS or with optional STARTTLS", () => {
    assert.equal(acceptsClearTextPasswords("None", true), true);
    assert.equal(acceptsClearTextPasswords(undefined, true), true);
    assert.equal(acceptsClearTextPasswords("StartTls", false), true);
    assert.equal(acceptsClearTextPasswords("StartTls", true), false);
    assert.equal(acceptsClearTextPasswords("ImplicitTls", false), false);
});

test("only a change that removes the encryption asks the administrator", () => {
    assert.deepEqual(protocolsLosingEncryption(safe, safe), []);
    assert.deepEqual(protocolsLosingEncryption(safe, { ...safe, imapTlsMode: "ImplicitTls" }), []);
    assert.deepEqual(protocolsLosingEncryption(safe, { ...safe, imapTlsMode: "None" }), ["IMAP"]);
    assert.deepEqual(protocolsLosingEncryption(safe, { ...safe, pop3SecureConnectionRequired: false }), ["POP3"]);
    const open = { ...safe, imapTlsMode: "None", pop3TlsMode: "None" };
    assert.deepEqual(protocolsLosingEncryption(safe, open), ["IMAP", "POP3"]);
    assert.deepEqual(protocolsLosingEncryption(open, open), [], "an accepted risk is not asked for again");
    assert.deepEqual(protocolsLosingEncryption(open, safe), []);
});

test("the question names the protocols", () => {
    assert.match(encryptionRiskText(["IMAP", "POP3"]), /^IMAP and POP3 will accept passwords without encryption/);
});
