/** The command and its answer for the setup of the Entra application without a sign-in from the server (ADR-100). */

/** Delegated permissions of Microsoft Graph: openid, profile, email. */
const permissions = '[{"resourceAppId":"00000003-0000-0000-c000-000000000000","resourceAccess":['
    + '{"id":"37f7f235-527c-4136-accd-4a02d197296e","type":"Scope"},'
    + '{"id":"14dad69e-099b-42c9-810b-d002981feec1","type":"Scope"},'
    + '{"id":"64a6cdd6-aab1-4aaf-94b8-3cc8405e90d0","type":"Scope"}]}]';

const guid = "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}";

/**
 * Name of the application at Microsoft. Empty when the address is not a complete https address (http only for localhost) or has
 * characters that a redirect URI at Microsoft may not contain, so nothing can end the quotes in the command.
 */
export function setupAppName(redirectUri: string): string {
    const uri = redirectUri.trim();
    if (!/^(https:\/\/[\w.-]+|http:\/\/localhost)(:\d+)?\/[\w./%~-]*$/i.test(uri)) return "";
    return `Huherko FakeSMTP (${uri.split("/")[2].replace(/:\d+$/, "")})`;
}

/** A Bash command for Azure Cloud Shell; empty for a wrong address. */
export function setupCommand(redirectUri: string): string {
    const name = setupAppName(redirectUri);
    if (!name) return "";
    return `ID=$(az ad app create --display-name '${name}' --sign-in-audience AzureADMyOrg`
        + ` --public-client-redirect-uris '${redirectUri.trim()}' --required-resource-accesses '${permissions}' --query appId -o tsv)`
        + ` && az ad sp create --id "$ID" -o none && echo "tenant=$(az account show --query tenantId -o tsv) client=$ID"`;
}

/** Reads the last line that the command prints; null when it is not there. */
export function parseSetupResult(text: string): { tenantId: string; clientId: string } | null {
    const m = new RegExp(`tenant=(${guid})\\s+client=(${guid})`, "i").exec(text);
    return m ? { tenantId: m[1].toLowerCase(), clientId: m[2].toLowerCase() } : null;
}
