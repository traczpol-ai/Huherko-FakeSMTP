// Grouping of the administrator tabs of the main window into three menus (ADR-074).
// Tab names (and therefore routes) are unchanged; only the navigation is grouped.
export interface TabGroup {
    id: string;
    label: string;
    tabs: string[];
}

export const tabGroups: TabGroup[] = [
    { id: "access", label: "Access", tabs: ["users", "usergroups", "objectgroups"] },
    { id: "monitoring", label: "Monitoring", tabs: ["sessions", "serverlog", "audit", "readlog", "diagnostics"] }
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
    sessions: "Sessions", serverlog: "Server Log", audit: "Audit", readlog: "Read log", diagnostics: "Diagnostics",
    listeners: "Listeners", tlscertificate: "TLS certificate", entra: "Entra ID", branding: "Branding",
    exportaccess: "Export access", apitokens: "API tokens", passkeys: "Passkeys", relayrules: "Relay rules"
};

// ADR-080: Settings sections grouped in a vertical navigation (a grouped select on narrow screens).
// Names are the tab names of the dialog; routes (settingsPanelRoutes) are unchanged.
export const settingsNavGroups: TabGroup[] = [
    { id: "general", label: "General", tabs: ["general", "usersettings", "desktop", "branding", "retention", "logfiles"] },
    { id: "servers", label: "Mail servers", tabs: ["smtp", "imap", "pop3", "listeners", "tlscertificate"] },
    { id: "routing", label: "Routing and relay", tabs: ["mailboxes", "relay", "relayrules"] },
    { id: "security", label: "Security and identity", tabs: ["passkeys", "entra", "apitokens", "exportaccess"] }
];

export const settingsTabLabels: Record<string, string> = {
    general: "General", usersettings: "User Settings", desktop: "Desktop", branding: "Branding", retention: "Retention", logfiles: "Log files",
    smtp: "SMTP Server", imap: "IMAP Server", pop3: "POP3 Server", listeners: "Listeners", tlscertificate: "TLS certificate",
    mailboxes: "Mailboxes", relay: "Message Relay", relayrules: "Relay rules",
    passkeys: "Passkeys", entra: "Entra ID", apitokens: "API tokens", exportaccess: "Export access"
};
