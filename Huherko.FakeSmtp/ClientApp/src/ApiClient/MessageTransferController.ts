import axios from "axios";

/** Import i eksport wiadomości (.eml, .msg) z jawnymi dostępami (ADR-061). */
export interface ImportTargetUser { id: string; userName: string; }
export interface ImportTargetGroup { id: number; name: string; }
export interface ImportTargets { users: ImportTargetUser[]; groups: ImportTargetGroup[]; }

export interface ImportFileResult {
    fileName: string;
    success: boolean;
    messageId?: string;
    subject?: string;
    format?: string;
    error?: string;
}

export interface ImportResponse { results: ImportFileResult[]; imported: number; failed: number; }

export type ExportFormat = "eml" | "msg";

export default class MessageTransferController {
    private readonly baseUrl = "/api/messages";

    public async targets(): Promise<ImportTargets> {
        return (await axios.get(`${this.baseUrl}/import/targets`)).data as ImportTargets;
    }

    public async import(files: File[], userIds: string[], groupIds: number[], folder: string | null): Promise<ImportResponse> {
        const form = new FormData();
        files.forEach(f => form.append("files", f, f.name));
        userIds.forEach(id => form.append("userIds", id));
        groupIds.forEach(id => form.append("groupIds", String(id)));
        if (folder) {
            form.append("folder", folder);
        }
        return (await axios.post(`${this.baseUrl}/import`, form)).data as ImportResponse;
    }

    /** Pobiera jedną wiadomość jako plik, kilka jako ZIP; zapis przez przeglądarkę, więc działa na bieżącej sesji (cookie + CSRF). */
    public async download(ids: string[], format: ExportFormat): Promise<void> {
        const response = await axios.post(`${this.baseUrl}/export`, { ids, format }, { responseType: "blob" });
        const disposition: string = response.headers["content-disposition"] ?? "";
        const match = /filename\*=UTF-8''([^;]+)|filename="?([^";]+)"?/i.exec(disposition);
        const name = match ? decodeURIComponent(match[1] ?? match[2]) : `messages.${ids.length > 1 ? "zip" : format}`;
        const url = URL.createObjectURL(response.data as Blob);
        const link = document.createElement("a");
        link.href = url;
        link.download = name;
        document.body.appendChild(link);
        link.click();
        link.remove();
        URL.revokeObjectURL(url);
    }
}
