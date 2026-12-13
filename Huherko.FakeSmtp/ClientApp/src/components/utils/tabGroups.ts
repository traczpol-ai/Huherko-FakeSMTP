// Grouping of the administrator tabs of the main window into three menus (ADR-074).
// Tab names (and therefore routes) are unchanged; only the navigation is grouped.
export interface TabGroup {
    id: string;
    label: string;
    tabs: string[];
}

export const tabGroups: TabGroup[] = [
    { id: "access", label: "Access", tabs: ["users", "usergroups", "objectgroups"] },
    { id: "monitoring", label: "Monitoring", tabs: ["sessions", "serverlog", "audit", "diagnostics"] }
];

// Server configuration lives only in the top-right Settings dialog (it used to be a separate
// "Server settings" menu). These are its panel tabs; the old routes open the dialog on them.
export const settingsPanelTabs: string[] = ["listeners", "tlscertificate", "entra", "branding", "exportaccess", "apitokens", "passkeys", "relayrules"];

export const settingsPanelRoutes: Record<string, string> = {
    "/listeners": "listeners", "/tls-certificate": "tlscertificate", "/entra": "entra",
    "/branding": "branding", "/export-access": "exportaccess", "/api-tokens": "apitokens", "/passkeys": "passkeys", "/relay-rules": "relayrules"
};

export function tabGroupOf(tab: string): TabGroup | undefined {
    return tabGroups.find(g => g.tabs.includes(tab));
}

export const tabLabels: Record<string, string> = {
    users: "Users", usergroups: "User groups", objectgroups: "Object groups",
    sessions: "Sessions", serverlog: "Server Log", audit: "Audit", diagnostics: "Diagnostics",
    listeners: "Listeners", tlscertificate: "TLS certificate", entra: "Entra ID", branding: "Branding",
    exportaccess: "Export access", apitokens: "API tokens", passkeys: "Passkeys", relayrules: "Relay rules"
};
