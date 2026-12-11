import axios from "axios";

/** Foldery pocztowe zalogowanego użytkownika (ADR-058): każdy użytkownik ma własną strukturę. */
export interface UserFolder {
    id: string;
    parentId: string | null;
    name: string;
    /** Ścieżka z separatorem "/" (np. "Projekty/Alfa"); jej używa parametr folderName listy wiadomości. */
    path: string;
    kind: "Custom" | "Inbox" | "Drafts" | "Sent" | "Deleted" | "Junk" | "Archive";
    depth: number;
    isSystem: boolean;
}

export interface BulkMailResult {
    updated: string[];
    removed: string[];
    notFound: string[];
}

export default class MailFoldersController {
    private readonly baseUrl = "/api/mail/folders";

    public async list(): Promise<UserFolder[]> {
        return (await axios.get(this.baseUrl)).data as UserFolder[];
    }

    public async create(name: string, parentId: string | null): Promise<UserFolder> {
        return (await axios.post(this.baseUrl, { name, parentId })).data as UserFolder;
    }

    public async update(id: string, name: string, parentId: string | null, moveToRoot: boolean): Promise<UserFolder> {
        return (await axios.put(`${this.baseUrl}/${id}`, { name, parentId, moveToRoot })).data as UserFolder;
    }

    public async remove(id: string): Promise<void> {
        await axios.delete(`${this.baseUrl}/${id}`);
    }

    public async move(ids: string[], folderId: string): Promise<BulkMailResult> {
        return (await axios.post("/api/messages/bulk/move", { ids, folderId })).data as BulkMailResult;
    }

    public async copy(ids: string[], folderId: string): Promise<BulkMailResult> {
        return (await axios.post("/api/messages/bulk/copy", { ids, folderId })).data as BulkMailResult;
    }

    /** Pierwsze usunięcie: do Elementów usuniętych; drugie: z widoku użytkownika. Nie usuwa wiadomości z serwera. */
    public async trash(ids: string[]): Promise<BulkMailResult> {
        return (await axios.post("/api/messages/bulk/trash", { ids })).data as BulkMailResult;
    }
}
