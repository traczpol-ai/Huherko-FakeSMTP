import test from "node:test";
import assert from "node:assert/strict";
import { b64urlToBytes, bytesToB64url, serializeAssertion, serializeAttestation, toCreationOptions, toRequestOptions } from "../src/webauthn.ts";

test("base64url round trip without padding", () => {
    const bytes = new Uint8Array([251, 255, 254, 0, 1, 2, 3]);
    const text = bytesToB64url(bytes);
    assert.ok(!/[+/=]/.test(text));
    assert.deepEqual(Array.from(b64urlToBytes(text)), Array.from(bytes));
});

test("creation options decode binary members and keep device requirements", () => {
    const json = {
        rp: { id: "example.test", name: "Test" },
        user: { id: bytesToB64url(new Uint8Array([1, 2, 3])), name: "ann", displayName: "Ann" },
        challenge: bytesToB64url(new Uint8Array([9, 8, 7, 6])),
        pubKeyCredParams: [{ type: "public-key", alg: -7 }],
        timeout: 60000,
        attestation: "none",
        authenticatorSelection: { userVerification: "required", residentKey: "preferred" },
        excludeCredentials: [{ type: "public-key", id: bytesToB64url(new Uint8Array([5, 5])) }],
    };
    const options = toCreationOptions(json);
    assert.deepEqual(Array.from(options.user.id), [1, 2, 3]);
    assert.deepEqual(Array.from(options.challenge), [9, 8, 7, 6]);
    assert.equal(options.authenticatorSelection.userVerification, "required");
    assert.deepEqual(Array.from(options.excludeCredentials[0].id), [5, 5]);
});

test("request options always require user verification and decode allowed credentials", () => {
    const options = toRequestOptions({
        challenge: bytesToB64url(new Uint8Array([1])),
        rpId: "example.test",
        allowCredentials: [{ type: "public-key", id: bytesToB64url(new Uint8Array([4, 4])) }],
    });
    assert.equal(options.userVerification, "required");
    assert.deepEqual(Array.from(options.allowCredentials[0].id), [4, 4]);
    assert.equal(options.rpId, "example.test");
});

test("assertion and attestation are serialised as base64url", () => {
    const buf = (...n: number[]) => new Uint8Array(n).buffer;
    const assertion = serializeAssertion({
        id: "abc", rawId: buf(1, 2), type: "public-key",
        response: { authenticatorData: buf(3), signature: buf(4), clientDataJSON: buf(5), userHandle: new ArrayBuffer(0) },
    });
    assert.equal(assertion.rawId, bytesToB64url(new Uint8Array([1, 2])));
    assert.equal(assertion.response.userHandle, undefined);
    const attestation = serializeAttestation({
        id: "abc", rawId: buf(1), type: "public-key",
        response: { attestationObject: buf(7), clientDataJSON: buf(8), getTransports: () => ["internal"] },
    });
    assert.deepEqual(attestation.response.transports, ["internal"]);
});
