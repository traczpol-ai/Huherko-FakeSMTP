function escapeHtml(text: string): string {
    return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&#39;");
}

/**
 * Body of a reply with the original message quoted. The date and the sender come from the message headers, so they are
 * text and must be escaped: unescaped, `Name <a@example.com>` loses its address and a crafted From header adds markup
 * (for example a remote image) to the reply. `quotedHtml` must already be safe HTML.
 */
export function replyBodyHtml(receivedDate: unknown, from: string | null | undefined, quotedHtml: string): string {
    return `<br/><br/>On ${escapeHtml(String(receivedDate ?? ""))} ${escapeHtml(from ?? "")} wrote:<br/><br/><blockquote type="cite">${quotedHtml}</blockquote>`;
}
