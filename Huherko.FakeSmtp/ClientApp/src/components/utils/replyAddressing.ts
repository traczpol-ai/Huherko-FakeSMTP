import Header from "../../ApiClient/Header";

/**
 * Adresaci odpowiedzi (ADR-049, poprawka błędu zgłoszonego w upstream smtp4dev jako issue #2158).
 *
 * Wcześniej szukano nagłówka przez `h.name.localeCompare("Reply-To")`, które zwraca 0 przy zgodności,
 * więc `find` brał pierwszy NIEPASUJĄCY nagłówek (zwykle `Received` z datą) i wpisywał go w pole Do.
 * Nazwy nagłówków porównujemy bez rozróżniania wielkości liter (RFC 5322, sekcja 1.2.2).
 */
export function findHeaderValue(headers: Header[] | null | undefined, name: string): string | null {
    const wanted = name.toLowerCase();
    const header = (headers ?? []).find(h => (h?.name ?? "").toLowerCase() === wanted);
    const value = header?.value?.trim();
    return value ? value : null;
}

/** Pole Do odpowiedzi: Reply-To, a gdy go nie ma, nadawca. Przy „odpowiedz wszystkim” dochodzą adresaci To. */
export function replyToAddresses(headers: Header[] | null | undefined, from: string, to: string[] | null | undefined, replyAll: boolean): string {
    const primary = findHeaderValue(headers, "Reply-To") ?? from;
    if (!replyAll) {
        return primary;
    }

    return [primary, ...(to ?? [])].filter(a => !!a && a.trim().length > 0).join(", ");
}
