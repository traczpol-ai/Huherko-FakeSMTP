// Grouping of the administrator tabs of the main window into three menus (ADR-074).
// Tab names (and therefore routes) are unchanged; only the navigation is grouped.
export interface TabGroup {
    id: string;
    label: string;
    tabs: string[];
}

export const tabGroups: TabGroup[] = [
    { id: "access", label: "Access", tabs: ["users", "usergroups", "objectgroups"] },
    { id: "monitoring", label: "Monitoring", tabs: ["sessions", "serverlog", "audit", "diagnostics"] },
    { id: "server", label: "Server settings", tabs: ["listeners", "tlscertificate", "entra", "branding", "exportaccess", "relayrules"] }
];

export function tabGroupOf(tab: string): TabGroup | undefined {
    return tabGroups.find(g => g.tabs.includes(tab));
}

export const tabLabels: Record<string, string> = {
    users: "Users", usergroups: "User groups", objectgroups: "Object groups",
    sessions: "Sessions", serverlog: "Server Log", audit: "Audit", diagnostics: "Diagnostics",
    listeners: "Listeners", tlscertificate: "TLS certificate", entra: "Entra ID", branding: "Branding",
    exportaccess: "Export access", relayrules: "Relay rules"
};
