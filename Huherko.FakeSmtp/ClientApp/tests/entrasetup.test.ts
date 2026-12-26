import test from "node:test";
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { parseSetupResult, setupCommand } from "../src/components/utils/entraSetup.ts";

const uri = "https://mail.example:8443/fakesmtp/api/account/entra/callback";
const tenant = "11111111-1111-1111-1111-111111111111";
const client = "22222222-2222-2222-2222-222222222222";

test("the command is valid Bash, passes the address and the permissions, and its output can be read back", () => {
    // A stand-in for the Azure CLI that writes its arguments to stderr.
    const az = `az() { printf '%s\\n' "$@" >&2; case "$*" in *"app create"*) echo ${client};; *"account show"*) echo ${tenant};; esac; }; exec 2>&1; `;
    const out = execFileSync("bash", ["-c", az + setupCommand(uri)], { encoding: "utf8" });
    const lines = out.split("\n");
    assert.equal(lines[lines.indexOf("--public-client-redirect-uris") + 1], uri);
    assert.equal(lines[lines.indexOf("--display-name") + 1], "Huherko FakeSMTP (mail.example)");
    assert.equal(JSON.parse(lines[lines.indexOf("--required-resource-accesses") + 1])[0].resourceAccess.length, 3);
    assert.deepEqual(parseSetupResult(out), { tenantId: tenant, clientId: client });
});

test("addresses that Microsoft refuses or that could leave the quotes give no command", () => {
    for (const bad of ["", "http://mail.example/cb", "https://mail.example", "https://mail.example/'; rm -rf ~; '", "https://mail.example/$(id)", "https://mail.example/a b"]) {
        assert.equal(setupCommand(bad), "", bad);
    }
    assert.notEqual(setupCommand("http://localhost:5000/api/account/entra/callback"), "");
});

test("other text is not taken for a result", () => {
    assert.equal(parseSetupResult("ERROR: Insufficient privileges"), null);
    assert.equal(parseSetupResult(`tenant= client=${client}`), null);
});
