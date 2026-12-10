import MessageSearchCriteria, { searchCriteriaToQuery } from "./MessageSearchCriteria";
import MailboxCounts from "./MailboxCounts";
import MessageSummary from './MessageSummary';
import Message from './Message';
import FileStreamResult from './FileStreamResult';
import MessageRelayOptions from './MessageRelayOptions';
import axios from "axios";
import PagedResult from './PagedResult';

/** ADR-049: wynik hurtowego usuwania. */
export interface BulkMarkReadResult {
    updated: string[];
    notFound: string[];
}

export interface BulkDeleteResult {
    deleted: string[];
    /** Nie istnieją albo są poza zakresem użytkownika. */
    notFound: string[];
}

export interface BulkRelayItemResult {
    id: string;
    status: "relayed" | "blocked" | "failed" | "notFound";
    detail: string | null;
}

export interface BulkRelayResult {
    results: BulkRelayItemResult[];
}

export interface MessageHtmlForDisplay {
    html: string;
    /** false tylko, gdy Administrator wyłączył sanitizację. */
    sanitized: boolean;
    /** true, gdy sanitizacja serwera coś usunęła. */
    modified: boolean;
}

export default class MessagesController {

    constructor() {
    }

    private apiBaseUrl = `api/Messages`;

    public getNewSummaries_url(lastSeenMessageId: string | null, mailboxName: string, pageSize: number = 50): string {
        return `${this.apiBaseUrl}/new?mailboxName=${mailboxName}&lastSeenMessageId=${encodeURIComponent(lastSeenMessageId ?? "")}&pageSize=${pageSize}`;
    }

    public async getNewSummaries(lastSeenMessageId: string|null, mailboxName: string, pageSize: number = 50): Promise<MessageSummary[]> {

        return (await axios.get(this.getNewSummaries_url(lastSeenMessageId, mailboxName, pageSize), null || undefined)).data as MessageSummary[];
    }

    public getSummaries_url(mailboxName: string, searchTerms: string, sortColumn: string, sortIsDescending: boolean, page: number = 1, pageSize: number = 25, folderName: string | null = null, search: MessageSearchCriteria | null = null): string {
        let url = `${this.apiBaseUrl}?mailboxName=${encodeURIComponent(mailboxName)}&searchTerms=${encodeURIComponent(searchTerms)}&sortColumn=${encodeURIComponent(sortColumn)}&sortIsDescending=${sortIsDescending}&page=${page}&pageSize=${pageSize}`;
        if (folderName) {
            url += `&folderName=${encodeURIComponent(folderName)}`;
        }
        url += searchCriteriaToQuery(search);
        return url;
    }

    public async getSummaries(mailboxName: string, searchTerms: string, sortColumn: string, sortIsDescending: boolean, page: number = 1, pageSize: number = 25, folderName: string | null = null, search: MessageSearchCriteria | null = null): Promise<PagedResult<MessageSummary>> {

        return (await axios.get(this.getSummaries_url(mailboxName, searchTerms, sortColumn, sortIsDescending, page, pageSize, folderName, search), null || undefined)).data as PagedResult<MessageSummary>;
    }

    // get: api/Messages/counts (etap 7: liczniki tylko w zakresie ACL)
    public getCounts_url(): string {
        return `${this.apiBaseUrl}/counts`;
    }

    public async getCounts(): Promise<MailboxCounts[]> {
        return (await axios.get(this.getCounts_url(), null || undefined)).data as MailboxCounts[];
    }

    // get: api/Messages/${encodeURIComponent(id)}  
    public getMessage_url(id: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}`;
    }

    public async getMessage(id: string): Promise<Message> {

        return (await axios.get(this.getMessage_url(id), null || undefined)).data as Message;
    }

    // post: api/Messages/${encodeURIComponent(id)}  
    public markMessageRead_url(id: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/markRead`;
    }

    public async markMessageRead(id: string): Promise<void> {

        return (await axios.post(this.markMessageRead_url(id), null || undefined)).data as void;
    }

    public async markAllMessageRead(mailboxName: string): Promise<void> {
        return await axios.post(`${this.apiBaseUrl}/markAllRead?mailboxName=${encodeURIComponent(mailboxName)}`);
    }

    // get: api/Messages/${encodeURIComponent(id)}/download  
    public downloadMessage_url(id: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/download`;
    }

    public async downloadMessage(id: string): Promise<FileStreamResult> {

        return (await axios.get(this.downloadMessage_url(id), null || undefined)).data as FileStreamResult;
    }

    // post: api/Messages/${encodeURIComponent(id)}/relay  
    public relayMessage_url(id: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/relay`;
    }

    public async relayMessage(id: string, options: MessageRelayOptions): Promise<void> {
        return (await axios.post(this.relayMessage_url(id), options || undefined)).data as void;
    }

    // post: api/Messages/${encodeURIComponent(id)}/reply  
    public reply_url(id: string, from: string, to: string, cc: string, bcc: string, deliverToAll: boolean, subject: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/reply?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}&cc=${encodeURIComponent(cc)}&bcc=${encodeURIComponent(bcc)}&deliverToAll=${encodeURIComponent(deliverToAll)}&subject=${encodeURIComponent(subject)}`;
    }

    public async reply(id: string, from: string, to: string, cc: string, bcc: string, deliverToAll: boolean, subject: string, bodyHtml: string, attachments?: File[]): Promise<void> {
        // If attachments provided, use multipart/form-data, otherwise use text/html
        if (attachments && attachments.length > 0) {
            const formData = new FormData();
            formData.append('bodyHtml', bodyHtml);
            attachments.forEach(file => {
                formData.append('attachments', file);
            });
            return (await axios.post(this.reply_url(id, from, to, cc, bcc, deliverToAll, subject), formData, { 
                headers: { "Content-Type": "multipart/form-data" } 
            })).data as void;
        } else {
            return (await axios.post(this.reply_url(id, from, to, cc, bcc, deliverToAll, subject), bodyHtml || undefined, { 
                headers: { "Content-Type": "text/html" } 
            })).data as void;
        }
    }

    // post: api/Messages/send  
    public send_url(from: string, to: string, cc: string, bcc: string, deliverToAll: boolean, subject: string): string {
        return `${this.apiBaseUrl}/send?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}&cc=${encodeURIComponent(cc)}&bcc=${encodeURIComponent(bcc)}&deliverToAll=${encodeURIComponent(deliverToAll)}&subject=${encodeURIComponent(subject)}`;
    }

    public async send(from: string, to: string, cc: string, bcc: string, deliverToAll: boolean, subject: string, bodyHtml: string, attachments?: File[]): Promise<void> {
        // If attachments provided, use multipart/form-data, otherwise use text/html
        if (attachments && attachments.length > 0) {
            const formData = new FormData();
            formData.append('bodyHtml', bodyHtml);
            attachments.forEach(file => {
                formData.append('attachments', file);
            });
            return (await axios.post(this.send_url(from, to, cc, bcc, deliverToAll, subject), formData, { 
                headers: { "Content-Type": "multipart/form-data" } 
            })).data as void;
        } else {
            return (await axios.post(this.send_url(from, to, cc, bcc, deliverToAll, subject), bodyHtml || undefined, { 
                headers: { "Content-Type": "text/html" } 
            })).data as void;
        }
    }

    // get: api/Messages/${encodeURIComponent(id)}/part/${encodeURIComponent(partid)}/content  
    public getPartContent_url(id: string, partid: string, download: boolean): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/part/${encodeURIComponent(partid)}/content?download=${download}`;
    }

    public async getPartContent(id: string, partid: string, download: boolean): Promise<FileStreamResult> {

        return (await axios.get(this.getPartContent_url(id, partid, download), null || undefined)).data as FileStreamResult;
    }

    // get: api/Messages/${encodeURIComponent(id)}/part/${encodeURIComponent(partid)}/source  
    public getPartSource_url(id: string, partid: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/part/${encodeURIComponent(partid)}/source`;
    }

    public async getPartSource(id: string, partid: string): Promise<string> {

        return (await axios.get(this.getPartSource_url(id, partid), null || undefined)).data as string;
    }

    // get: api/Messages/${encodeURIComponent(id)}/part/${encodeURIComponent(partid)}/raw  
    public getPartSourceRaw_url(id: string, partid: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/part/${encodeURIComponent(partid)}/raw`;
    }

    public async getPartSourceRaw(id: string, partid: string): Promise<string> {

        return (await axios.get(this.getPartSourceRaw_url(id, partid), null || undefined)).data as string;
    }

    // get: api/Messages/${encodeURIComponent(id)}/raw  
    public getMessageSourceRaw_url(id: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/raw`;
    }

    public async getMessageSourceRaw(id: string): Promise<string> {

        return (await axios.get(this.getMessageSourceRaw_url(id), null || undefined)).data as string;
    }

    // get: api/Messages/${encodeURIComponent(id)}/source  
    public getMessageSource_url(id: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/source`;
    }

    public async getMessageSource(id: string): Promise<string> {

        return (await axios.get(this.getMessageSource_url(id), null || undefined)).data as string;
    }

    // get: api/Messages/${encodeURIComponent(id)}/html  
    public getMessageHtml_url(id: string, sanitize: boolean | null = null): string {
        const url = `${this.apiBaseUrl}/${encodeURIComponent(id)}/html`;
        return sanitize === null ? url : `${url}?sanitize=${sanitize}`;
    }

    /**
     * Etap 10c: HTML do wyświetlenia. Serwer zawsze sanitizuje, chyba że Administrator poprosi o sanitize=false
     * (albo ma włączone DisableMessageSanitisation i sanitize nie jest podane).
     */
    public async getMessageHtmlForDisplay(id: string, sanitize: boolean | null = null): Promise<MessageHtmlForDisplay> {
        const response = await axios.get(this.getMessageHtml_url(id, sanitize), { responseType: 'text', transformResponse: (d: any) => d });
        return {
            html: response.data as string,
            sanitized: String(response.headers['x-fakesmtp-html-sanitized']).toLowerCase() !== 'false',
            modified: String(response.headers['x-fakesmtp-html-modified']).toLowerCase() === 'true'
        };
    }

    public async getMessageHtml(id: string): Promise<string> {

        return (await axios.get(this.getMessageHtml_url(id), null || undefined)).data as string;
    }

    // get: api/Messages/${encodeURIComponent(id)}/plaintext  
    public getMessagePlainText_url(id: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}/plaintext`;
    }

    public async getMessagePlainText(id: string): Promise<string> {

        return (await axios.get(this.getMessagePlainText_url(id), null || undefined)).data as string;
    }

    // delete: api/Messages/${encodeURIComponent(id)}  
    public delete_url(id: string): string {
        return `${this.apiBaseUrl}/${encodeURIComponent(id)}`;
    }

    public async delete(id: string): Promise<void> {

        return (await axios.delete(this.delete_url(id), null || undefined)).data as void;
    }

    // delete: api/Messages/*  
    public deleteAll_url(mailboxName: string): string {
        return `${this.apiBaseUrl}/*?mailboxName=${encodeURIComponent(mailboxName)}`;
    }

    public async deleteAll(mailboxName: string): Promise<void> {

        return (await axios.delete(this.deleteAll_url(mailboxName), null || undefined)).data as void;
    }

    // post: api/Messages/bulk/markRead: tylko wskazane wiadomości (read=false oznacza jako nieprzeczytane)
    public async bulkMarkRead(ids: string[], read: boolean): Promise<BulkMarkReadResult> {
        return (await axios.post(`${this.apiBaseUrl}/bulk/markRead`, { ids, read })).data as BulkMarkReadResult;
    }

    // post: api/Messages/bulk/delete (ADR-049)
    public async bulkDelete(ids: string[]): Promise<BulkDeleteResult> {
        return (await axios.post(`${this.apiBaseUrl}/bulk/delete`, { ids })).data as BulkDeleteResult;
    }

    // post: api/Messages/bulk/relay (ADR-049)
    public async bulkRelay(ids: string[], overrideRecipientAddresses: string[] | null): Promise<BulkRelayResult> {
        return (await axios.post(`${this.apiBaseUrl}/bulk/relay`, { ids, overrideRecipientAddresses })).data as BulkRelayResult;
    }

    // put: api/Messages
    public import_url(mailboxName: string, folderName?: string | null): string {
        const folder = folderName ? `&folderName=${encodeURIComponent(folderName)}` : "";
        return `${this.apiBaseUrl}?mailboxName=${encodeURIComponent(mailboxName)}${folder}`;
    }

    /** ADR-049: folderName (np. "Sent") musi istnieć w skrzynce; brak = INBOX. */
    public async import(emlContent: string, mailboxName: string, folderName?: string | null): Promise<string> {
        return (await axios.put(this.import_url(mailboxName, folderName), emlContent, {
            headers: { 
                'Content-Type': 'message/rfc822' 
            }
        })).data;
    }

    public getFolders_url(mailboxName: string): string {
        return `${this.apiBaseUrl}/folders?mailboxName=${encodeURIComponent(mailboxName)}`;
    }

    public async getFolders(mailboxName: string): Promise<string[]> {
        return (await axios.get(this.getFolders_url(mailboxName), null || undefined)).data as string[];
    }
}