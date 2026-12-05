// Etap 7 (ADR-024): kryteria wyszukiwania strukturalnego dla GET /api/messages. Puste pola są pomijane.
export default interface MessageSearchCriteria {
    from?: string;
    to?: string;
    subject?: string;
    messageId?: string;
    cc?: string;
    receivedFrom?: Date | null;
    receivedTo?: Date | null;
    sourceIp?: string;
    listener?: string;
    hasAttachments?: boolean | null;
    mailFrom?: string;
    rcptTo?: string;
}

export function emptySearchCriteria(): MessageSearchCriteria {
    return {
        from: "", to: "", subject: "", messageId: "",
        cc: "", receivedFrom: null, receivedTo: null, sourceIp: "", listener: "",
        hasAttachments: null, mailFrom: "", rcptTo: ""
    };
}

/** Parametry zapytania dla ustawionych kryteriów (daty jako ISO z przesunięciem UTC). */
export function searchCriteriaToQuery(criteria: MessageSearchCriteria | null | undefined): string {
    if (!criteria) {
        return "";
    }

    const parts: string[] = [];
    for (const [key, value] of Object.entries(criteria)) {
        if (value === null || value === undefined) {
            continue;
        }

        if (value instanceof Date) {
            parts.push(`${key}=${encodeURIComponent(value.toISOString())}`);
        } else if (typeof value === "boolean") {
            parts.push(`${key}=${value}`);
        } else if (typeof value === "string" && value.trim() !== "") {
            parts.push(`${key}=${encodeURIComponent(value.trim())}`);
        }
    }

    return parts.length ? "&" + parts.join("&") : "";
}

/** Liczba ustawionych kryteriów (zakres dat liczony jako jedno). */
export function activeSearchCriteriaCount(criteria: MessageSearchCriteria | null | undefined): number {
    if (!criteria) {
        return 0;
    }

    let count = 0;
    for (const [key, value] of Object.entries(criteria)) {
        if (key === "receivedTo") {
            continue;
        }

        if (key === "receivedFrom") {
            if (criteria.receivedFrom || criteria.receivedTo) count++;
            continue;
        }

        if (typeof value === "string" ? value.trim() !== "" : value !== null && value !== undefined) {
            count++;
        }
    }

    return count;
}
