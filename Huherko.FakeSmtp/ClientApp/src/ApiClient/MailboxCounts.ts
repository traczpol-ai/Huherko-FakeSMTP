// Etap 7 (ADR-024): liczniki z GET /api/messages/counts, liczone wyłącznie w zakresie ACL użytkownika.
export interface FolderCounts {
    name: string;
    total: number;
    unread: number;
}

export default interface MailboxCounts {
    name: string;
    total: number;
    unread: number;
    folders: FolderCounts[];
}
