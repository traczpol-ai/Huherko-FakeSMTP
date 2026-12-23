<template>
    <div class="messagelist" @click="closeContextMenu" @keydown.esc="closeContextMenu">

        <el-dialog v-model="composeDialogVisible" title="Send" destroy-on-close append-to-body align-center width="80%">
        <template #header="{ titleId, titleClass }"><span :id="titleId" :class="titleClass">Send</span><helplink article="compose-and-reply" /></template>
            <messagecompose @closed="() => composeDialogVisible=false" />
        </el-dialog>

        <mailfolders v-if="foldersDialogVisible" @closed="foldersDialogVisible = false" @changed="onFoldersChanged" />
        <mailrules v-if="rulesDialogVisible" :draft="ruleDraft" @closed="closeRules" />
        <messageimport v-if="importDialogVisible" @closed="importDialogVisible = false" @imported="onImported" />
        <exportwizard v-if="exportDialogVisible" :selected-ids="exportIds" :folder="selectedFolder" :search-terms="searchTerm" @closed="exportDialogVisible = false" />

        <el-dialog v-model="detailsVisible" title="Message details" width="560px" append-to-body align-center destroy-on-close>
            <el-descriptions v-if="detailsMessage" :column="1" border size="small">
                <el-descriptions-item label="From">{{ detailsMessage.from }}</el-descriptions-item>
                <el-descriptions-item label="To">{{ detailsMessage.to.join(', ') }}</el-descriptions-item>
                <el-descriptions-item label="Subject">{{ detailsMessage.subject }}</el-descriptions-item>
                <el-descriptions-item label="Received">{{ formatDate(0, 0, detailsMessage.receivedDate) }}</el-descriptions-item>
                <el-descriptions-item label="Attachments">{{ detailsMessage.attachmentCount }}</el-descriptions-item>
                <el-descriptions-item label="State">{{ detailsMessage.isUnread ? 'Unread' : 'Read' }}{{ detailsMessage.isRelayed ? ', relayed' : '' }}</el-descriptions-item>
                <el-descriptions-item label="Folder">{{ selectedFolder }}</el-descriptions-item>
                <el-descriptions-item label="Message id">{{ detailsMessage.id }}</el-descriptions-item>
            </el-descriptions>
        </el-dialog>

        <div v-if="folderCtx" class="ctxmenu foldermenu" :style="{ left: folderCtx.x + 'px', top: folderCtx.y + 'px' }" @click.stop @contextmenu.prevent>
            <div class="ctxitem" @click="folderCtxAction('open')">Open</div>
            <div class="ctxitem" @click="folderCtxAction('create')">New subfolder...</div>
            <div class="ctxitem" :class="{ disabled: folderCtx.folder.isSystem }" @click="!folderCtx.folder.isSystem && folderCtxAction('rename')">Rename...</div>
            <div class="ctxitem" :class="{ disabled: folderCtx.folder.isSystem }" @click="!folderCtx.folder.isSystem && folderCtxAction('delete')">Delete folder...</div>
        </div>

        <div v-if="ctxVisible" class="ctxmenu" :style="{ left: ctxX + 'px', top: ctxY + 'px' }" @click.stop @contextmenu.prevent>
            <div class="ctxitem" @click="ctxOpen">Open</div>
            <div class="ctxitem" :class="{ disabled: !canMarkMessagesRead }" @click="canMarkMessagesRead && ctxMarkRead(true)">Mark as read</div>
            <div class="ctxitem" :class="{ disabled: !canMarkMessagesRead }" @click="canMarkMessagesRead && ctxMarkRead(false)">Mark as unread</div>
            <template v-if="userFolders.length > 0">
                <div class="ctxsep"></div>
                <div class="ctxitem hassub" @mouseenter="ctxSub = 'move'">Move to &#9656;</div>
                <div class="ctxitem hassub" @mouseenter="ctxSub = 'copy'">Copy to &#9656;</div>
                <div class="ctxitem" @mouseenter="ctxSub = ''" @click="ctxArchive">Archive</div>
                <div class="ctxitem" @mouseenter="ctxSub = ''" @click="ctxTrash">Delete</div>
                <div v-if="isDeletedFolder" class="ctxitem" @mouseenter="ctxSub = ''" @click="ctxRestore">Restore</div>
            </template>
            <div class="ctxsep"></div>
            <div class="ctxitem" @mouseenter="ctxSub = ''" @click="ctxDownload('eml')">Download EML{{ ctxTargets.length > 1 ? ` (${ctxTargets.length}, ZIP)` : '' }}</div>
            <div class="ctxitem" @mouseenter="ctxSub = ''" @click="ctxDownload('msg')">Download MSG{{ ctxTargets.length > 1 ? ` (${ctxTargets.length}, ZIP)` : '' }}</div>
            <div class="ctxitem" @mouseenter="ctxSub = ''" @click="ctxExport">Export...</div>
            <div v-if="userFolders.length > 0" class="ctxitem" :class="{ disabled: ctxTargets.length !== 1 }" @mouseenter="ctxSub = ''" @click="ctxTargets.length === 1 && ctxCreateRule()">Create rule from message...</div>
            <div class="ctxitem" :class="{ disabled: ctxTargets.length !== 1 }" @mouseenter="ctxSub = ''" @click="ctxTargets.length === 1 && ctxDetails()">Details</div>
            <div v-if="ctxSub" class="ctxsubmenu" :style="{ left: ctxSubLeft + 'px' }">
                <div v-for="f in userFolders" :key="ctxSub + f.id" class="ctxitem" @click="ctxMove(f, ctxSub === 'copy')">
                    <span :style="{ paddingLeft: f.depth * 12 + 'px' }">{{ f.name }}</span>
                </div>
            </div>
        </div>

        <div class="toolbar">


            <el-button v-if="isAdministrator"
                       v-on:click="composeDialogVisible=true"
                       :disabled="!isRelayAvailable"
                       :title="isRelayAvailable ? 'Compose' : relayUnavailableTitle">Compose</el-button>

            <el-button icon="Download"
                       class="exportmessagesbutton"
                       v-on:click="openExport()"
                       title="Export messages to CSV, XLSX, EML or MSG (selected messages, a folder, search results or everything)">Export</el-button>

            <el-button icon="Upload"
                       class="importmessagesbutton"
                       v-on:click="importDialogVisible = true"
                       title="Import .eml and .msg files and choose who gets access">Import</el-button>

            <el-button v-if="isAdministrator"
                       v-on:click="showFileSelector"
                       icon="Upload"
                       :disabled="!selectedMailbox"
                       title="Import EML files into the selected mailbox (access follows the recipients and ACL rules)">Import to mailbox</el-button>

            <el-button-group>
                <!-- ADR-049: przy zaznaczonych wierszach (checkboxy) przyciski działają na całym zaznaczeniu. -->
                <el-button icon="Delete"
                           class="trashbutton"
                           v-on:click="trashSelected()"
                           :disabled="!selectedmessage && checkedMessages.length == 0"
                           :title="isDeletedFolder ? 'Remove from your mailbox (other users keep the message)' : 'Move to Deleted Items'">Delete{{ checkedMessages.length ? ` (${checkedMessages.length})` : '' }}</el-button>

                <el-dropdown trigger="click" @command="(c: any) => moveOrCopySelected(c.folder, c.copy)">
                    <el-button icon="FolderOpened" class="movebutton" :disabled="!selectedmessage && checkedMessages.length == 0" title="Move or copy to one of your folders">Move to</el-button>
                    <template #dropdown>
                        <el-dropdown-menu>
                            <el-dropdown-item v-for="f in userFolders" :key="'m' + f.id" :command="{ folder: f, copy: false }">
                                <span :style="{ paddingLeft: f.depth * 14 + 'px' }">{{ f.name }}</span>
                            </el-dropdown-item>
                            <el-dropdown-item divided disabled>Copy to</el-dropdown-item>
                            <el-dropdown-item v-for="f in userFolders" :key="'c' + f.id" :command="{ folder: f, copy: true }">
                                <span :style="{ paddingLeft: f.depth * 14 + 'px' }">{{ f.name }}</span>
                            </el-dropdown-item>
                        </el-dropdown-menu>
                    </template>
                </el-dropdown>

                <el-button icon="FolderAdd" class="managefoldersbutton" title="Create, rename and delete your folders" @click="foldersDialogVisible = true">Folders</el-button>
                <el-button v-if="userFolders.length > 0" icon="SetUp" class="mailrulesbutton" title="Your mail rules (they only change your own view)" @click="openRules(null)">Rules</el-button>

                <el-button v-if="canDeleteMessages" icon="DeleteFilled"
                           class="deletebutton"
                           v-on:click="deleteSelected"
                           :disabled="(!selectedmessage && checkedMessages.length == 0)"
                           :title="'Permanently delete from the server for all users (DELETE_MESSAGE_FROM_SERVER)'">Delete from server{{ checkedMessages.length ? ` (${checkedMessages.length})` : '' }}</el-button>

                <el-button v-if="isAdministrator" v-on:click="relaySelected"
                           icon="d-arrow-right"
                           class="relaybutton"
                           :disabled="(!selectedmessage && checkedMessages.length == 0) || !isRelayAvailable"
                           :loading="isRelayInProgress"
                           :title="isRelayAvailable ? (checkedMessages.length ? `Relay ${checkedMessages.length} selected` : 'Relay') : relayUnavailableTitle">Relay{{ checkedMessages.length ? ` (${checkedMessages.length})` : '' }}...</el-button>
            </el-button-group>

            <el-button-group>
                <el-button icon="refresh"
                           v-on:click="refresh"
                           :disabled="loading || !selectedMailbox"
                           title="Refresh"></el-button>
                <el-button v-on:click="markSelectedRead(true)" class="markselectedread"
                           :disabled="loading || !canMarkMessagesRead || (!selectedmessage && checkedMessages.length == 0)"
                           :title="checkedMessages.length ? `Mark ${checkedMessages.length} selected as read` : 'Mark selected as read'">
                    <font-awesome-icon :icon="['fa-regular','envelope-open']" />
                </el-button>
                <el-button v-on:click="markSelectedRead(false)" class="markselectedunread"
                           :disabled="loading || !canMarkMessagesRead || (!selectedmessage && checkedMessages.length == 0)"
                           :title="checkedMessages.length ? `Mark ${checkedMessages.length} selected as unread` : 'Mark selected as unread'">
                    <font-awesome-icon :icon="['fa-regular','envelope']" />
                </el-button>
                <el-button v-on:click="markAllMessageRead" class="markallread"
                           :disabled="loading  || !selectedMailbox || !canMarkMessagesRead"
                           title="Mark all as read">
                    <font-awesome-icon :icon="['fa-solid','check-double']" />
                </el-button>
                <el-button icon="close" title="Clear" @click="clear" :disabled="!canDeleteMessages"></el-button>
            </el-button-group>


            <el-select style="flex: 1 0 200px;" v-model="selectedMailbox" class="fill">
                <el-option v-for="item in availableMailboxes"
                           :key="item.name"
                           :label="item.name"
                           :value="item.name">
                    <span>{{ item.name }}</span>
                    <el-tag v-if="mailboxUnread(item.name) > 0" class="unreadcount" size="small" round
                            :title="mailboxUnread(item.name) + ' unread'">{{ mailboxUnread(item.name) }}</el-tag>
                </el-option>

                <template #prefix>
                    <el-icon><MessageBox /></el-icon>
                </template>

            </el-select>

            <el-select v-if="userFolders.length === 0" style="flex: 1 0 150px;" v-model="selectedFolder" class="fill" :disabled="!selectedMailbox">
                <el-option v-for="folder in availableFolders"
                           :key="folder"
                           :label="folder"
                           :value="folder">
                    <span>{{ folder }}</span>
                    <el-tag v-if="folderUnread(folder) > 0" class="unreadcount" size="small" round
                            :title="folderUnread(folder) + ' unread'">{{ folderUnread(folder) }}</el-tag>
                </el-option>

                <template #prefix>
                    <el-icon><Files /></el-icon>
                </template>

            </el-select>



            <el-input class="fill"
                      v-model="searchTerm"
                      clearable
                      placeholder="Search"
                      prefix-icon="search"
                      style="flex: 1 0 150px" />

            <el-badge :value="activeCriteriaCount" :hidden="activeCriteriaCount == 0" type="primary">
                <el-button icon="Filter"
                           :type="showAdvancedSearch ? 'primary' : 'default'"
                           class="advancedsearchtoggle"
                           @click="showAdvancedSearch = !showAdvancedSearch"
                           title="Search by fields">Filters</el-button>
            </el-badge>
            <helplink article="message-list" />

        </div>

        <div v-if="showAdvancedSearch" class="advancedsearch">
            <el-form :model="criteria" label-position="top" size="small" @submit.prevent>
                <div class="advancedsearch-grid">
                    <el-form-item label="From" :error="criteriaErrors.from">
                        <el-input v-model="criteria.from" name="from" clearable />
                    </el-form-item>
                    <el-form-item label="To" :error="criteriaErrors.to">
                        <el-input v-model="criteria.to" name="to" clearable />
                    </el-form-item>
                    <el-form-item label="Subject" :error="criteriaErrors.subject">
                        <el-input v-model="criteria.subject" name="subject" clearable />
                    </el-form-item>
                    <el-form-item label="Message-ID" :error="criteriaErrors.messageId">
                        <el-input v-model="criteria.messageId" name="messageId" clearable placeholder="exact value" />
                    </el-form-item>
                    <el-form-item label="Cc" :error="criteriaErrors.cc">
                        <el-input v-model="criteria.cc" name="cc" clearable />
                    </el-form-item>
                    <el-form-item label="Received" :error="criteriaErrors.receivedTo || criteriaErrors.receivedFrom" class="advancedsearch-wide">
                        <el-date-picker v-model="receivedRange"
                                        type="datetimerange"
                                        start-placeholder="From"
                                        end-placeholder="To"
                                        :default-time="defaultRangeTimes"
                                        clearable />
                    </el-form-item>
                    <el-form-item label="Source IP" :error="criteriaErrors.sourceIp">
                        <el-input v-model="criteria.sourceIp" name="sourceIp" clearable placeholder="10.0.0.5 or 10.0.0.0/8" />
                    </el-form-item>
                    <el-form-item label="SMTP listener" :error="criteriaErrors.listener">
                        <el-input v-model="criteria.listener" name="listener" clearable placeholder="2525 or 10.0.0.5:2525" />
                    </el-form-item>
                    <el-form-item label="Attachments">
                        <el-select v-model="criteria.hasAttachments" name="hasAttachments" clearable placeholder="Any">
                            <el-option :value="true" label="With attachments" />
                            <el-option :value="false" label="Without attachments" />
                        </el-select>
                    </el-form-item>
                    <el-form-item label="MAIL FROM" :error="criteriaErrors.mailFrom">
                        <el-input v-model="criteria.mailFrom" name="mailFrom" clearable />
                    </el-form-item>
                    <el-form-item label="RCPT TO" :error="criteriaErrors.rcptTo">
                        <el-input v-model="criteria.rcptTo" name="rcptTo" clearable />
                    </el-form-item>
                </div>
                <el-button @click="clearCriteria" :disabled="activeCriteriaCount == 0" class="clearcriteria">Clear filters</el-button>
            </el-form>
        </div>

        <el-alert v-if="error" type="error" title="Error" show-icon>
            {{ error.message }}
            <el-button v-on:click="refresh">Retry</el-button>
        </el-alert>

        <div class="listbody">
        <aside v-if="userFolders.length > 0" class="foldertree" aria-label="Folders">
            <el-tree ref="folderTree"
                     :data="folderTreeData"
                     node-key="path"
                     :props="{ label: 'label', children: 'children' }"
                     :current-node-key="selectedFolder"
                     :default-expanded-keys="folderTreeExpanded"
                     highlight-current
                     :expand-on-click-node="false"
                     @node-click="onFolderNodeClick"
                     @node-contextmenu="onFolderNodeContextMenu">
                <template #default="{ data }">
                    <span class="foldernode" :data-folder-path="data.path"
                          :class="{ dropover: dropTarget === data.path }"
                          @dragover.prevent="onFolderDragOver($event, data)"
                          @dragleave="onFolderDragLeave(data)"
                          @drop.prevent="onFolderDrop($event, data)">
                        <el-icon class="foldericon">
                            <Message v-if="data.kind === 'Inbox'" />
                            <Promotion v-else-if="data.kind === 'Sent'" />
                            <Document v-else-if="data.kind === 'Drafts'" />
                            <Delete v-else-if="data.kind === 'Deleted'" />
                            <Warning v-else-if="data.kind === 'Junk'" />
                            <Box v-else-if="data.kind === 'Archive'" />
                            <Folder v-else />
                        </el-icon>
                        <span class="foldername" :class="{ hasunread: folderUnread(data.path) > 0 }">{{ data.label }}</span>
                        <el-tag v-if="folderUnread(data.path) > 0" class="unreadcount foldercount" size="small" round
                                :title="folderUnread(data.path) + ' unread'">{{ folderUnread(data.path) }}</el-tag>
                    </span>
                </template>
            </el-tree>
            <el-button class="foldertree-new" size="small" text icon="FolderAdd" title="Create a new top-level folder" @click="createFolder(null)">New folder</el-button>
        </aside>
        <div class="listmain" @dragstart="onRowDragStart">
        <el-table :data="messages"
                  v-loading="loading"
                  :empty-text="emptyText"
                  highlight-current-row
                  @current-change="handleCurrentChange"
                  @row-contextmenu="onRowContextMenu"
                  @selection-change="handleSelectionChange"
                  @sort-change="sort"
                  :default-sort="{ prop: 'receivedDate', order: 'descending' }"
                  class="table"
                  row-key="id"
                  :row-class-name="getRowClass"
                  :row-attrs="getRowAttrs"
                  ref="table"
                  stripe>
            <el-table-column v-if="canSelectMultiple" type="selection" width="36" class-name="selectcolumn" />
            <el-table-column property="receivedDate"
                             label="Received"
                             width="160"
                             sortable="custom"
                             :formatter="formatDate"></el-table-column>
            <el-table-column property="from"
                             label="From"
                             width="140"
                             sortable="custom"></el-table-column>
            <el-table-column property="to"
                             label="To"
                             width="180"
                             sortable="custom">
                <template #default="scope">
                    <div style="display: flow; gap: 6px;">
                        <div v-for="recip in scope.row.to" :key="recip">
                            <strong v-if="(scope.row.deliveredTo??'').includes(recip)">{{recip}}</strong>
                            <span v-if="!(scope.row.deliveredTo??'').includes(recip)">{{recip}}</span>
                        </div>
                    </div>
                </template>
            </el-table-column>
            <el-table-column property="isRelayed"
                             label=""
                             width="28">
                <template #default="scope">

                    <el-tooltip effect="light"
                                content="Message has been relayed"
                                placement="top-start">
                        <span> <i v-if="scope.row.isRelayed" class="fas fa-share-square"></i></span>
                    </el-tooltip>
                </template>
            </el-table-column>
            <el-table-column property="subject" label="Subject" sortable="custom">
                <template #default="scope">
                    {{ scope.row.subject }}
                    <i class="paperclip"
                       v-if="scope.row.attachmentCount"
                       :title="scope.row.attachmentCount + ' attachments'"></i>
                </template>
            </el-table-column>
            <el-table-column property="hasWarnings"
                             label=""
                             width="28">
                <template #default="scope">
                    <el-tooltip effect="light"
                                content="Message has warnings"
                                placement="top-start">
                        <el-icon v-if="scope.row.hasWarnings" style="color: orange;">
                            <Warning />
                        </el-icon>
                    </el-tooltip>
                </template>
            </el-table-column>
        </el-table>
        <messagelistpager :paged-data="pagedServerMessages"
                          @on-current-page-change="handlePaginationCurrentChange"
                          @on-page-size-change="handlePaginationPageSizeChange"></messagelistpager>
        </div>
        </div>
    </div>
</template>
<script lang="ts">
    import { Component, Watch, Prop, Vue, toNative, Emit } from "vue-facing-decorator";
    import { ElMessageBox, ElNotification, TableInstance } from "element-plus";
    import MessagesController from "../ApiClient/MessagesController";
    import MessageSummary from "../ApiClient/MessageSummary";
    import HubConnectionManager from "../HubConnectionManager";
    import sortedArraySync from "../sortedArraySync";
    import { Mutex } from "async-mutex";
    import MessageNotificationManager from "../MessageNotificationManager";
    import { debounce } from "ts-debounce";
    import ServerController from "../ApiClient/ServerController";
    import ClientSettingsManager from "../ApiClient/ClientSettingsManager";
    import { getGlobalRouter } from "../router";

    import PagedResult, { EmptyPagedResult } from "@/ApiClient/PagedResult";
    import Messagelistpager from "@/components/messagelistpager.vue";
    import Mailbox from "../ApiClient/Mailbox";
    import MailboxesController from "../ApiClient/MailboxesController";
    import MessageCompose from "@/components/messagecompose.vue";
    import { getCachedAccount } from "@/AccountState";
    import MessageSearchCriteria, { emptySearchCriteria, activeSearchCriteriaCount } from "@/ApiClient/MessageSearchCriteria";
    import MailboxCounts from "@/ApiClient/MailboxCounts";
    import MailFolders from "@/components/mailfolders.vue";
    import MailFoldersController, { UserFolder } from "@/ApiClient/MailFoldersController";
    import { buildFolderTree, expandablePaths, dragIds, FolderTreeNode } from "@/components/utils/folderTree";
    import MailRules from "@/components/mailrules.vue";
    import MessageImport from "@/components/messageimport.vue";
    import ExportWizard from "@/components/exportwizard.vue";
    import MessageTransferController from "@/ApiClient/MessageTransferController";
    import MailRulesController, { MailRuleDraft } from "@/ApiClient/MailRulesController";

    @Component({
        components: {
            Messagelistpager,
            mailfolders: MailFolders,
            mailrules: MailRules,
            messageimport: MessageImport,
            exportwizard: ExportWizard,
            messagecompose: MessageCompose
        },
    })
    class MessageList extends Vue {

        private selectedSortDescending: boolean = true;
        private selectedSortColumn: string = "receivedDate";
        private static readonly MAILBOX_STORAGE_KEY = "fakesmtp-selected-mailbox";
        private isInitialLoad: boolean = true;
        private suppressRouteUpdate: boolean = false;

        page: number = 1;

        pagedServerMessages: PagedResult<MessageSummary> | undefined = EmptyPagedResult<MessageSummary>();

        @Prop({ default: null })
        connection: HubConnectionManager | null = null;

        messages: MessageSummary[] = [];
        selectedMailbox: string | null = null;
        selectedFolder: string = "INBOX"; // Default to INBOX folder
        availableFolders: string[] = [];

        isRelayInProgress: boolean = false;
        isRelayAvailable: boolean = false;

        // Etap 4: przyciski zgodne z uprawnieniami nadanymi przez administratora (serwer egzekwuje je niezależnie).
        relayUnavailableTitle = "External relay and delivery are disabled (Settings > Message Relay)";

        get isAdministrator(): boolean {
            return getCachedAccount()?.isAdministrator === true;
        }

        get canDeleteMessages(): boolean {
            return getCachedAccount()?.canDeleteMessages === true;
        }

        get canMarkMessagesRead(): boolean {
            return getCachedAccount()?.canMarkMessagesRead === true;
        }

        /** ADR-049: zaznaczanie wielu ma sens tylko, gdy użytkownik może usuwać albo (administrator) przekazywać. */
        get canSelectMultiple(): boolean {
            return true;
        }

        foldersDialogVisible = false;
        exportDialogVisible = false;
        exportIds: string[] = [];
        userFolders: UserFolder[] = [];

        openExport(explicit?: MessageSummary[]) {
            this.exportIds = (explicit ?? this.currentTargets()).map(m => m.id);
            this.exportDialogVisible = true;
        }

        ctxExport() {
            const targets = this.ctxTargets;
            this.closeContextMenu();
            this.openExport(targets);
        }

        // ADR-067: drzewo folderów po lewej stronie listy.
        get folderTreeData(): FolderTreeNode[] {
            return buildFolderTree(this.userFolders);
        }

        get folderTreeExpanded(): string[] {
            return expandablePaths(this.folderTreeData);
        }

        folderCtx: { x: number; y: number; folder: UserFolder } | null = null;
        dropTarget: string | null = null;

        private folderByPath(path: string): UserFolder | undefined {
            return this.userFolders.find(f => f.path === path);
        }

        onFolderNodeClick(node: FolderTreeNode) {
            this.folderCtx = null;
            this.selectedFolder = node.path;
        }

        onFolderNodeContextMenu(event: MouseEvent, node: FolderTreeNode) {
            event.preventDefault();
            const folder = this.folderByPath(node.path);
            if (!folder) {
                return;
            }

            this.closeContextMenu();
            this.folderCtx = {
                x: Math.min(event.clientX, window.innerWidth - 220),
                y: Math.min(event.clientY, window.innerHeight - 160),
                folder,
            };
        }

        async folderCtxAction(action: "open" | "create" | "rename" | "delete") {
            const ctx = this.folderCtx;
            this.folderCtx = null;
            if (!ctx) {
                return;
            }

            if (action === "open") {
                this.selectedFolder = ctx.folder.path;
            } else if (action === "create") {
                await this.createFolder(ctx.folder);
            } else if (action === "rename") {
                await this.renameFolder(ctx.folder);
            } else {
                await this.deleteFolder(ctx.folder);
            }
        }

        async createFolder(parent: UserFolder | null) {
            try {
                const { value } = await ElMessageBox.prompt(parent ? `Subfolder of "${parent.path}"` : "Folder name", "New folder",
                    { confirmButtonText: "Create", cancelButtonText: "Cancel", inputPattern: /\S/, inputErrorMessage: "Name is required" });
                await new MailFoldersController().create(value, parent?.id ?? null);
                await this.onFoldersChanged();
            } catch (e: any) {
                this.reportFolderError(e);
            }
        }

        async renameFolder(folder: UserFolder) {
            try {
                const { value } = await ElMessageBox.prompt("New name", "Rename folder",
                    { confirmButtonText: "Rename", cancelButtonText: "Cancel", inputValue: folder.name, inputPattern: /\S/, inputErrorMessage: "Name is required" });
                const wasSelected = this.selectedFolder === folder.path;
                await new MailFoldersController().update(folder.id, value, null, false);
                await this.onFoldersChanged();
                if (wasSelected) {
                    const renamed = this.userFolders.find(f => f.id === folder.id);
                    if (renamed) {
                        this.selectedFolder = renamed.path;
                    }
                }
            } catch (e: any) {
                this.reportFolderError(e);
            }
        }

        async deleteFolder(folder: UserFolder) {
            try {
                await ElMessageBox.confirm(`Delete folder "${folder.path}" and its subfolders? Messages in them move to Deleted Items.`, "Delete folder",
                    { confirmButtonText: "Delete", cancelButtonText: "Cancel", type: "warning" });
                await new MailFoldersController().remove(folder.id);
                await this.onFoldersChanged();
            } catch (e: any) {
                this.reportFolderError(e);
            }
        }

        private reportFolderError(e: any) {
            if (e === "cancel" || e === "close" || e?.action) {
                return;
            }

            ElNotification.error({ title: "Folders", message: e?.response?.data?.title || e?.message || "Operation failed." });
        }

        // Przeciąganie wiadomości z listy na folder w drzewie: przeniesienie, z klawiszem Ctrl kopiowanie.
        private rowIndexOf(event: Event): number {
            const tr = (event.target as HTMLElement | null)?.closest?.("tr.el-table__row");
            if (!tr || !tr.parentElement) {
                return -1;
            }

            return Array.from(tr.parentElement.children).indexOf(tr);
        }

        onRowDragStart(event: DragEvent) {
            const index = this.rowIndexOf(event);
            const row = index >= 0 ? this.messages[index] : undefined;
            if (!row || !event.dataTransfer || this.userFolders.length === 0) {
                event.preventDefault();
                return;
            }

            const ids = dragIds(row.id, this.checkedMessages.map(m => m.id));
            event.dataTransfer.setData("application/x-huherko-messages", JSON.stringify(ids));
            event.dataTransfer.setData("text/plain", `${ids.length} message(s)`);
            event.dataTransfer.effectAllowed = "copyMove";
        }

        private makeRowsDraggable() {
            this.$nextTick(() => {
                const root = this.$el as HTMLElement | undefined;
                root?.querySelectorAll?.(".listmain tbody tr.el-table__row")?.forEach(tr => tr.setAttribute("draggable", this.userFolders.length > 0 ? "true" : "false"));
            });
        }

        onFolderDragOver(event: DragEvent, node: FolderTreeNode) {
            if (!event.dataTransfer?.types?.includes("application/x-huherko-messages")) {
                return;
            }

            event.dataTransfer.dropEffect = event.ctrlKey ? "copy" : "move";
            this.dropTarget = node.path;
        }

        onFolderDragLeave(node: FolderTreeNode) {
            if (this.dropTarget === node.path) {
                this.dropTarget = null;
            }
        }

        async onFolderDrop(event: DragEvent, node: FolderTreeNode) {
            this.dropTarget = null;
            const raw = event.dataTransfer?.getData("application/x-huherko-messages");
            const folder = this.folderByPath(node.path);
            if (!raw || !folder) {
                return;
            }

            let ids: string[] = [];
            try {
                ids = (JSON.parse(raw) as unknown[]).filter((x): x is string => typeof x === "string");
            } catch {
                return;
            }

            const targets = this.messages.filter(m => ids.includes(m.id));
            if (targets.length > 0) {
                await this.moveOrCopySelected(folder, event.ctrlKey, targets);
            }
        }

        get isDeletedFolder(): boolean {
            return this.selectedFolder === "Deleted Items";
        }

        async onFoldersChanged() {
            await this.loadFolders();
            await this.refreshCounts();
        }

        private currentTargets(): MessageSummary[] {
            return this.checkedMessages.length > 0 ? this.checkedMessages : (this.selectedmessage ? [this.selectedmessage] : []);
        }

        /** ADR-058: indywidualne usunięcie: najpierw do Elementów usuniętych, potem z widoku użytkownika. */
        async trashSelected(explicit?: MessageSummary[]) {
            // QA-004: a click handler bound without parentheses receives the MouseEvent; only an array is a target list.
            const targets = Array.isArray(explicit) ? explicit : this.currentTargets();
            if (targets.length === 0) {
                return;
            }

            if (this.isDeletedFolder) {
                try {
                    await ElMessageBox.confirm(`Remove ${targets.length} message(s) from your mailbox? Other users who have access keep them.`, "Remove from mailbox",
                        { confirmButtonText: "Remove", cancelButtonText: "Cancel", type: "warning" });
                } catch {
                    return;
                }
            }

            this.loading = true;
            try {
                const result = await new MailFoldersController().trash(targets.map(m => m.id));
                if (this.selectedmessage && result.updated.includes(this.selectedmessage.id)) {
                    (this.$refs.table as TableInstance).setCurrentRow(undefined);
                    this.handleCurrentChange(null);
                }
                if (result.notFound.length > 0) {
                    ElNotification.warning({ title: "Delete", message: `${result.notFound.length} message(s) no longer exist or are not available to you.` });
                }
                this.clearChecked();
                await this.refresh(false);
                await this.refreshCounts();
            } catch (e: any) {
                ElNotification.error({ title: "Delete Failed", message: e.response?.data?.title ?? e.message });
            } finally {
                this.loading = false;
            }
        }

        async moveOrCopySelected(folder: UserFolder, copy: boolean, explicit?: MessageSummary[]) {
            const targets = explicit ?? this.currentTargets();
            if (targets.length === 0) {
                return;
            }

            try {
                const controller = new MailFoldersController();
                const result = copy ? await controller.copy(targets.map(m => m.id), folder.id) : await controller.move(targets.map(m => m.id), folder.id);
                if (result.notFound.length > 0) {
                    ElNotification.warning({ title: copy ? "Copy" : "Move", message: `${result.notFound.length} message(s) no longer exist or are not available to you.` });
                }
                this.clearChecked();
                await this.refresh(false);
                await this.refreshCounts();
            } catch (e: any) {
                ElNotification.error({ title: copy ? "Copy Failed" : "Move Failed", message: e.response?.data?.title ?? e.message });
            }
        }

        // ADR-060: menu kontekstowe wiadomości i reguły poczty.
        ctxVisible = false;
        ctxX = 0;
        ctxY = 0;
        ctxSub: "" | "move" | "copy" = "";
        ctxTargets: MessageSummary[] = [];
        importDialogVisible = false;
        rulesDialogVisible = false;
        ruleDraft: MailRuleDraft | null = null;
        detailsVisible = false;
        detailsMessage: MessageSummary | null = null;

        get ctxSubLeft(): number {
            return 190;
        }

        onRowContextMenu(row: MessageSummary, _column: unknown, event: MouseEvent) {
            event.preventDefault();
            // Prawy klik na zaznaczonym wierszu działa na całe zaznaczenie, na innym tylko na ten wiersz.
            this.ctxTargets = this.checkedMessages.some(m => m.id === row.id) ? [...this.checkedMessages] : [row];
            this.ctxSub = "";
            this.ctxX = Math.min(event.clientX, window.innerWidth - 400);
            this.ctxY = Math.min(event.clientY, window.innerHeight - 340);
            this.ctxVisible = true;
        }

        closeContextMenu() {
            this.folderCtx = null;
            this.ctxVisible = false;
            this.ctxSub = "";
        }

        ctxOpen() {
            const row = this.ctxTargets[0];
            this.closeContextMenu();
            if (row) {
                (this.$refs.table as TableInstance).setCurrentRow(row);
            }
        }

        async ctxMarkRead(read: boolean) {
            const targets = this.ctxTargets;
            this.closeContextMenu();
            try {
                await new MessagesController().bulkMarkRead(targets.map(m => m.id), read);
                await this.refresh(false);
                await this.refreshCounts();
            } catch (e: any) {
                ElNotification.error({ title: "Mark Messages Failed", message: e.response?.data?.detail ?? e.message });
            }
        }

        async ctxMove(folder: UserFolder, copy: boolean) {
            const targets = this.ctxTargets;
            this.closeContextMenu();
            await this.moveOrCopySelected(folder, copy, targets);
        }

        async ctxArchive() {
            const archive = this.userFolders.find(f => f.kind === "Archive");
            if (archive) {
                await this.ctxMove(archive, false);
            }
        }

        async ctxRestore() {
            const inbox = this.userFolders.find(f => f.kind === "Inbox");
            if (inbox) {
                await this.ctxMove(inbox, false);
            }
        }

        async ctxTrash() {
            const targets = this.ctxTargets;
            this.closeContextMenu();
            await this.trashSelected(targets);
        }

        async ctxDownload(format: "eml" | "msg") {
            const ids = this.ctxTargets.map(m => m.id);
            this.closeContextMenu();
            if (ids.length === 0) {
                return;
            }

            try {
                await new MessageTransferController().download(ids, format);
            } catch (e: any) {
                // Odpowiedź błędu przy responseType=blob jest Blobem, więc tytuł wyciągamy ręcznie.
                let message = e?.message ?? "Download failed";
                try {
                    const text = await (e?.response?.data as Blob)?.text?.();
                    message = (text && JSON.parse(text).title) || message;
                } catch { /* zostaje ogólny komunikat */ }
                ElNotification.error({ title: "Download Failed", message });
            }
        }

        async ctxCreateRule() {
            const target = this.ctxTargets[0];
            this.closeContextMenu();
            try {
                this.ruleDraft = await new MailRulesController().fromMessage(target.id);
                this.rulesDialogVisible = true;
            } catch (e: any) {
                ElNotification.error({ title: "Create rule", message: e.response?.data?.title ?? e.message });
            }
        }

        ctxDetails() {
            this.detailsMessage = this.ctxTargets[0] ?? null;
            this.closeContextMenu();
            this.detailsVisible = this.detailsMessage != null;
        }

        async onImported() {
            await this.refresh(false);
            await this.refreshCounts();
        }

        openRules(draft: MailRuleDraft | null) {
            this.ruleDraft = draft;
            this.rulesDialogVisible = true;
        }

        closeRules() {
            this.rulesDialogVisible = false;
            this.ruleDraft = null;
        }

        /** Wiadomości zaznaczone checkboxami (tylko bieżąca strona listy). */
        checkedMessages: MessageSummary[] = [];

        handleSelectionChange(selection: MessageSummary[]) {
            this.checkedMessages = selection;
        }

        private clearChecked() {
            (this.$refs.table as TableInstance | undefined)?.clearSelection();
            this.checkedMessages = [];
        }

        composeDialogVisible = false;

        // Etap 7 (ADR-024): wyszukiwanie strukturalne i liczniki nieprzeczytanych, oba liczone przez serwer w zakresie ACL.
        showAdvancedSearch: boolean = false;
        criteria: MessageSearchCriteria = emptySearchCriteria();
        criteriaErrors: Record<string, string> = {};
        receivedRange: Date[] | null = null;
        defaultRangeTimes = [new Date(2000, 0, 1, 0, 0, 0), new Date(2000, 0, 1, 23, 59, 59)];
        mailboxCounts: MailboxCounts[] = [];

        get activeCriteriaCount(): number {
            return activeSearchCriteriaCount(this.criteria);
        }

        mailboxUnread(name: string): number {
            return this.mailboxCounts.find(m => m.name === name)?.unread ?? 0;
        }

        folderUnread(folder: string): number {
            return this.mailboxCounts.find(m => m.name === this.selectedMailbox)
                ?.folders.find(f => f.name === folder)?.unread ?? 0;
        }

        clearCriteria() {
            this.receivedRange = null;
            this.criteria = emptySearchCriteria();
        }

        @Watch("receivedRange")
        onReceivedRangeChanged() {
            this.criteria.receivedFrom = this.receivedRange?.[0] ?? null;
            this.criteria.receivedTo = this.receivedRange?.[1] ?? null;
        }

        @Watch("criteria", { deep: true })
        onCriteriaChanged() {
            this.page = 1;
            this.criteriaErrors = {};
            this.debouncedDoSearch();
        }

        private static readonly CRITERIA_FIELDS = ["from", "to", "subject", "messageId", "cc", "receivedFrom", "receivedTo", "sourceIp", "listener", "hasAttachments", "mailFrom", "rcptTo"];

        /** Błędy 400 dla pól wyszukiwania pokazujemy przy polach zamiast ogólnego błędu listy. */
        private tryShowCriteriaErrors(e: any): boolean {
            const errors = e?.response?.status === 400 ? e.response.data?.errors : null;
            if (!errors) {
                return false;
            }

            const result: Record<string, string> = {};
            for (const [key, messages] of Object.entries(errors)) {
                const name = key.split(".").pop() ?? key;
                const field = MessageList.CRITERIA_FIELDS.find(f => f.toLowerCase() === name.toLowerCase());
                if (!field) {
                    return false;
                }
                result[field] = (messages as string[]).join(" ");
            }

            this.criteriaErrors = result;
            this.showAdvancedSearch = true;
            this.messages.splice(0, this.messages.length);
            this.pagedServerMessages = EmptyPagedResult<MessageSummary>();
            return true;
        }

        private async refreshCounts() {
            try {
                this.mailboxCounts = await new MessagesController().getCounts();
            } catch (e) {
                console.error("Failed to load message counts:", e);
                this.mailboxCounts = [];
            }
        }
        pendingSelectMessageAfterRefresh: MessageSummary | null = null;

        get emptyText() {
            if (this.loading) {
                return "Loading";
            }

            if (!this.selectedMailbox) {
                return "Select a mailbox to view messages";
            }

            const folderText = this.selectedFolder ? ` in folder '${this.selectedFolder}'` : '';
            if (this.activeCriteriaCount > 0) {
                return `No messages matching the search in mailbox '${this.selectedMailbox}'${folderText}`;
            }
            return this.searchTerm ?
                `No messages matching '${this.searchTerm}' in mailbox '${this.selectedMailbox}'${folderText}`
                : `No messages in mailbox '${this.selectedMailbox}'${folderText}`;
        }

        error: Error | null = null;
        selectedmessage: MessageSummary | null = null;
        searchTerm: string = "";
        loading: boolean = true;
        availableMailboxes: Mailbox[] | null = null;

        private messageNotificationManager: MessageNotificationManager | null = null;

        selectMessage(message: MessageSummary) {
            (this.$refs.table as TableInstance).setCurrentRow(message);
            this.handleCurrentChange(message);
        }

        @Emit("selected-message-changed")
        handleCurrentChange(message: MessageSummary | null) {
            this.selectedmessage = message;
            
            // Update URL with selected message
            if (!this.suppressRouteUpdate && !this.isInitialLoad) {
                this.updateRouteWithCurrentState();
            }
            
            return message;
        }

        async handlePaginationCurrentChange(page: number) {
            this.page = page;
            await this.refresh(false);
        }

        async handlePaginationPageSizeChange(pageSize: number) {
            ClientSettingsManager.updateClientSettings({ pageSize });
            await this.refresh(false);
        }

        formatDate(row: number, column: number, cellValue: Date): string {
            return cellValue?.toLocaleString();
        }


        getRowClass(event: { row: MessageSummary }): string {
            return event.row.isUnread ? "unread" : "read";
        }

        getRowAttrs(event: { row: MessageSummary }): Record<string, string> {
            return {
                'data-message-id': event.row.id
            };
        }

        async relaySelected() {
            if (this.checkedMessages.length > 0) {
                await this.relayChecked();
                return;
            }
            if (this.selectedmessage == null) {
                return;
            }

            let emails: string[];

            try {
                let dialogResult = await ElMessageBox.prompt(
                    "Email address(es) to relay to (separate multiple with ,)",
                    "Relay Message",
                    {
                        confirmButtonText: "OK",
                        inputValue: this.selectedmessage.to.join(","),
                        cancelButtonText: "Cancel",
                        inputPattern: /[^, ]+(, *[^, ]+)*/,
                        inputErrorMessage: "Invalid email addresses",
                    }
                );

                emails = dialogResult.value.split(",").map((e) => e.trim());
            } catch {
                return;
            }

            try {
                this.isRelayInProgress = true;
                await new MessagesController().relayMessage(this.selectedmessage.id, {
                    overrideRecipientAddresses: emails,
                });

                ElNotification.success({
                    title: "Relay Message Success",
                    message: "Completed OK",
                });
            } catch (e: any) {
                const message = e.response?.data?.detail ?? e.message;

                ElNotification.error({ title: "Relay Message Failed", message: message });
            } finally {
                this.isRelayInProgress = false;
            }
        }

        /**
         * ADR-049: relay zaznaczonych wiadomości. Puste pole = pierwotni odbiorcy każdej wiadomości.
         * Serwer stosuje reguły relay administratora do każdej wiadomości; wynik może być częściowy.
         */
        async relayChecked() {
            const ids = this.checkedMessages.map(m => m.id);
            let emails: string[] | null;
            try {
                const dialogResult = await ElMessageBox.prompt(
                    `Relay ${ids.length} message(s). Email address(es) to relay to (separate multiple with ,). Leave empty to relay each message to its original recipients.`,
                    "Relay Messages",
                    {
                        confirmButtonText: "OK",
                        inputValue: "",
                        cancelButtonText: "Cancel",
                        inputPattern: /^\s*$|[^, ]+(, *[^, ]+)*/,
                        inputErrorMessage: "Invalid email addresses",
                    }
                );
                const value = (dialogResult.value ?? "").trim();
                emails = value ? value.split(",").map((e) => e.trim()).filter(e => e) : null;
            } catch {
                return;
            }

            try {
                this.isRelayInProgress = true;
                const result = await new MessagesController().bulkRelay(ids, emails);
                const ok = result.results.filter(r => r.status === "relayed").length;
                const problems = result.results.filter(r => r.status !== "relayed");
                if (problems.length === 0) {
                    ElNotification.success({ title: "Relay Messages Success", message: `Relayed ${ok} of ${ids.length} message(s)` });
                } else {
                    const details = [...new Set(problems.map(p => p.status === "notFound" ? "Message not found" : (p.detail ?? p.status)))].join("; ");
                    ElNotification({
                        type: ok > 0 ? "warning" : "error",
                        title: ok > 0 ? "Relay Messages Partially Failed" : "Relay Messages Failed",
                        message: `Relayed ${ok} of ${ids.length} message(s). ${details}`,
                        duration: 8000,
                    });
                }
                this.clearChecked();
                await this.refresh(false);
            } catch (e: any) {
                const message = e.response?.data?.detail ?? e.message;
                ElNotification.error({ title: "Relay Messages Failed", message: message });
            } finally {
                this.isRelayInProgress = false;
            }
        }

        /** ADR-049: usunięcie zaznaczonych wiadomości po potwierdzeniu (uprawnienie nadaje administrator). */
        async deleteChecked() {
            const ids = this.checkedMessages.map(m => m.id);
            try {
                await ElMessageBox.confirm(`Delete ${ids.length} selected message(s)?`, "Delete Messages",
                    { confirmButtonText: "Delete", cancelButtonText: "Cancel", type: "warning" });
            } catch {
                return;
            }

            this.loading = true;
            try {
                const result = await new MessagesController().bulkDelete(ids);
                if (this.selectedmessage && result.deleted.includes(this.selectedmessage.id)) {
                    (this.$refs.table as TableInstance).setCurrentRow(undefined);
                    this.handleCurrentChange(null);
                }
                if (result.notFound.length > 0) {
                    ElNotification.warning({
                        title: "Delete Messages",
                        message: `Deleted ${result.deleted.length} of ${ids.length} message(s). ${result.notFound.length} no longer exist.`,
                    });
                } else {
                    ElNotification.success({ title: "Delete Messages", message: `Deleted ${result.deleted.length} message(s)` });
                }
                this.clearChecked();
                await this.refresh(false);
            } catch (e: any) {
                ElNotification.error({
                    title: "Delete Messages Failed",
                    message: e.response?.data?.detail ?? e.message,
                });
            } finally {
                this.loading = false;
            }
        }

        async deleteSelected() {
            if (!this.canDeleteMessages) {
                return;
            }
            if (this.checkedMessages.length > 0) {
                await this.deleteChecked();
                return;
            }
            if (this.selectedmessage == null) {
                return;
            }

            this.loading = true;

            let messageToDelete = this.selectedmessage;

            let nextIndex = this.messages.indexOf(messageToDelete) + 1;
            if (nextIndex < this.messages.length) {
                this.selectMessage(this.messages[nextIndex]);
            }

            try {
                await new MessagesController().delete(messageToDelete.id);
                await this.refresh(false);
            } catch (e: any) {
                ElNotification.error({
                    title: "Delete Message Failed",
                    message: e.message,
                });
            } finally {
                this.loading = false;
            }
        }

        showFileSelector() {
            // Create a hidden file input element
            const fileInput = document.createElement('input');
            fileInput.type = 'file';
            fileInput.accept = '.eml';
            fileInput.multiple = true;
            fileInput.style.display = 'none';
            
            // Handle file selection
            fileInput.addEventListener('change', (event: any) => {
                const files = event.target.files;
                if (files && files.length > 0) {
                    this.importFiles(Array.from(files));
                }
                // Clean up the temporary element
                document.body.removeChild(fileInput);
            });
            
            // Add to DOM and trigger click
            document.body.appendChild(fileInput);
            fileInput.click();
        }

        async importFiles(files: File[]) {
            if (files.length === 0) {
                return;
            }

            let successCount = 0;
            let failCount = 0;
            const importedIds: string[] = [];

            // Show initial progress notification and store reference to dismiss it later
            const progressNotification = ElNotification.info({
                title: "Import in Progress",
                message: `Importing ${files.length} file(s)...`,
                duration: 0  // Don't auto-dismiss, we'll handle it manually
            });

            try {
                for (const file of files) {
                    try {
                        // Read file content as text
                        const emlContent = await this.readFileAsText(file);
                        
                        // Call the import API for this single file
                        const messageId = await new MessagesController().import(emlContent, this.selectedMailbox!, this.selectedFolder || null);
                        
                        successCount++;
                        importedIds.push(messageId);
                        
                    } catch (e: any) {
                        failCount++;
                        const message = e.response?.data ?? e.message;
                        ElNotification.error({ 
                            title: "Import Failed", 
                            message: `${file.name}: ${message}`,
                            duration: 5000
                        });
                    }
                }

                // Show final success notification
                if (successCount > 0) {
                    ElNotification.success({
                        title: "Import Complete",
                        message: `Successfully imported ${successCount} of ${files.length} files`,
                        duration: 4000
                    });

                    // Refresh the message list
                    await this.refresh(false);
                    
                    // Select the first imported message by its specific ID with retry logic
                    if (importedIds.length > 0) {
                        const firstImportedId = importedIds[0];
                        
                        // Retry mechanism to wait for the imported message to appear in the list
                        let retryCount = 0;
                        const maxRetries = 10;
                        const retryDelay = 200; // 200ms between retries
                        
                        while (retryCount < maxRetries) {
                            const importedMessage = this.messages.find(m => m.id === firstImportedId);
                            if (importedMessage) {
                                this.selectMessage(importedMessage);
                                break;
                            }
                            
                            // Wait before retrying
                            await new Promise(resolve => setTimeout(resolve, retryDelay));
                            retryCount++;
                        }
                    }
                }
            } finally {
                // Always dismiss the progress notification when import completes
                progressNotification.close();
            }
        }

        readFileAsText(file: File): Promise<string> {
            return new Promise((resolve, reject) => {
                const reader = new FileReader();
                reader.onload = (e) => resolve(e.target?.result as string);
                reader.onerror = (e) => reject(new Error('Failed to read file'));
                reader.readAsText(file);
            });
        }

        async clear() {

            try {
                await ElMessageBox.confirm(`Delete all messages in mailbox '${this.selectedMailbox}'?`)
            } catch {
                return;
            }


            try {
                this.loading = true;
                await new MessagesController().deleteAll(this.selectedMailbox!);
                await this.refresh(true);
            } catch (e: any) {
                ElNotification.error({
                    title: "Delete All Messages Failed",
                    message: e.message,
                });
            } finally {
                this.loading = false;
            }
        }


        @Watch("searchTerm")
        onSearchTermChanged() {
            this.page = 1;
            this.debouncedDoSearch();
            // Don't update URL for search - filters not stored in URL
        }
        
        // S11-019: created per component in created(). In a field initialiser "this" is the sample object that
        // vue-facing-decorator reads the defaults from, so the search refreshed that object and not the list.
        debouncedDoSearch!: () => void;

        created() {
            this.debouncedDoSearch = debounce(() => this.refresh(false), 200);
        }

        @Watch("selectedMailbox")
        async onMailboxChanged() {
            this.initialMailboxLoadDone = false;
            this.messageNotificationManager = new MessageNotificationManager(this.selectedMailbox,
                (message) => {
                    if (this.selectedFolder && this.selectedFolder != "INBOX") {
                        this.selectedFolder = "INBOX";
                        this.pendingSelectMessageAfterRefresh = message;
                        return;
                    }

                    this.selectMessage(message);
                    this.handleCurrentChange(message);
                }
            );
            // Default to INBOX folder when mailbox changes
            this.selectedFolder = "INBOX";
            await this.loadFolders();
            await this.refresh(true, false);

            // Save selected mailbox to localStorage
            if (this.selectedMailbox) {
                localStorage.setItem(MessageList.MAILBOX_STORAGE_KEY, this.selectedMailbox);
            } else {
                localStorage.removeItem(MessageList.MAILBOX_STORAGE_KEY);
            }

            // Update URL route only AFTER initial load and not suppressed
            if (!this.isInitialLoad && !this.suppressRouteUpdate) {
                this.updateRouteWithCurrentState();
            }
        }

        @Watch("messages")
        onMessagesChangedForDrag() {
            this.makeRowsDraggable();
        }

        @Watch("userFolders")
        onUserFoldersChangedForDrag() {
            this.makeRowsDraggable();
        }

        @Watch("selectedFolder")
        async onFolderChanged() {
            await this.refresh(false);
            // Update URL with folder filter
            if (!this.suppressRouteUpdate && !this.isInitialLoad) {
                this.updateRouteWithCurrentState();
            }
        }

        async loadFolders() {
            if (this.selectedMailbox) {
                try {
                    this.availableFolders = await new MessagesController().getFolders(this.selectedMailbox);
                    try {
                        this.userFolders = await new MailFoldersController().list();
                    } catch {
                        this.userFolders = [];
                    }
                    if (this.availableFolders.length > 0 && !this.availableFolders.includes(this.selectedFolder)) {
                        this.selectedFolder = this.availableFolders.includes("INBOX")
                            ? "INBOX"
                            : this.availableFolders[0];
                    }
                } catch (error) {
                    console.error("Failed to load folders:", error);
                    this.availableFolders = [];
                }
            } else {
                this.availableFolders = [];
            }
        }

        private lastSort: string | null = null;
        private lastSortDescending: boolean = false;
        private mutex = new Mutex();

        initialMailboxLoadDone = false;

        /** Oznacza (jako przeczytane albo nieprzeczytane) wyłącznie zaznaczone wiadomości, a bez zaznaczenia otwartą wiadomość. */
        async markSelectedRead(read: boolean) {
            const targets = this.checkedMessages.length > 0 ? this.checkedMessages : (this.selectedmessage ? [this.selectedmessage] : []);
            if (targets.length === 0 || !this.canMarkMessagesRead) {
                return;
            }

            try {
                const result = await new MessagesController().bulkMarkRead(targets.map(m => m.id), read);
                if (result.notFound.length > 0) {
                    ElNotification.warning({
                        title: "Mark Messages",
                        message: `Updated ${result.updated.length} of ${targets.length} message(s). ${result.notFound.length} no longer exist or are not available to you.`,
                    });
                }
                await this.refresh(false);
                await this.refreshCounts();
            } catch (e: any) {
                ElNotification.error({ title: "Mark Messages Failed", message: e.response?.data?.detail ?? e.message });
            }
        }

        async markAllMessageRead() {
            await new MessagesController().markAllMessageRead(this.selectedMailbox!);
            await this.refreshCounts();
        }

        async refresh(includeNotifications: boolean, silent: boolean = false) {
            if (!silent) this.loading = true;
            let unlock = await this.mutex.acquire();
            try {
                this.error = null;

                const server = await this.connection!.getServer()
                // Etap 10b (ADR-028): Compose/Relay tylko, gdy administrator włączył zewnętrzne dostarczanie.
                this.isRelayAvailable = !!server.relayExternalDeliveryAllowed;

                const mailboxes = await new MailboxesController().getAll();
                this.availableMailboxes = mailboxes.sort((a, b) => a.name.localeCompare(b.name));
                if (!this.selectedMailbox) {
                    // Priority order for mailbox selection on initial load:
                    // 1. URL route parameter (for bookmarks/direct links)
                    // 2. localStorage (for persistent selection)
                    // 3. Server default mailbox
                    // 4. Last mailbox alphabetically
                    let mailboxToSelect: string | null = null;
                    
                    if (this.isInitialLoad) {
                        // Check URL route parameter first
                        const routeMailbox = this.$route.params.mailbox as string | undefined;
                        if (routeMailbox) {
                            const decodedMailbox = decodeURIComponent(routeMailbox);
                            mailboxToSelect = this.availableMailboxes.find(m => m.name === decodedMailbox)?.name ?? null;
                        }
                        
                        // If not in URL, check localStorage
                        if (!mailboxToSelect) {
                            const storedMailbox = localStorage.getItem(MessageList.MAILBOX_STORAGE_KEY);
                            if (storedMailbox) {
                                mailboxToSelect = this.availableMailboxes.find(m => m.name === storedMailbox)?.name ?? null;
                            }
                        }
                    }
                    
                    // Fall back to server default or last mailbox
                    if (!mailboxToSelect) {
                        mailboxToSelect = this.availableMailboxes.find(m => m.name == server.currentUserDefaultMailboxName)?.name ?? this.availableMailboxes[this.availableMailboxes.length - 1]?.name ?? null;
                    }
                    
                    // Suppress route update during initial load to avoid redundant navigation
                    this.suppressRouteUpdate = true;
                    this.selectedMailbox = mailboxToSelect;
                    
                    // On initial load, restore folder from URL path params
                    if (this.isInitialLoad) {
                        const params = this.$route.params;
                        if (params.folder) {
                            this.selectedFolder = params.folder as string;
                        }
                    }
                    
                    this.suppressRouteUpdate = false;
                } else {
                    //Potentially removed mailbox
                    this.selectedMailbox = this.availableMailboxes.find(m => m.name == this.selectedMailbox)?.name ?? null;
                }

                // Get current pageSize from settings
                const clientSettings = await ClientSettingsManager.getClientSettings();
                const pageSize = clientSettings.pageSize || 25;

                // Copy in case they are mutated during the async load below
                let sortColumn = this.selectedSortColumn;
                let sortDescending = this.selectedSortDescending;

                if (!this.selectedMailbox) {
                    this.pagedServerMessages = { currentPage: 1, firstRowOnPage: 0, lastRowOnPage: 0, pageCount: 1, rowCount: 0, pageSize: pageSize, results: [] };
                } else {

                    this.pagedServerMessages = await new MessagesController().getSummaries(
                        this.selectedMailbox,
                        this.searchTerm,
                        sortColumn,
                        sortDescending,
                        this.page,
                        pageSize,
                        this.selectedFolder || null,
                        this.criteria
                    );
                }

                if (
                    !this.lastSort ||
                    this.lastSort != sortColumn ||
                    this.lastSortDescending != sortDescending ||
                    this.pagedServerMessages.results.length == 0
                ) {
                    this.messages.splice(
                        0,
                        this.messages.length,
                        ...this.pagedServerMessages.results
                    );
                } else {
                    sortedArraySync(
                        this.pagedServerMessages.results,
                        this.messages,
                        (a: MessageSummary, b: MessageSummary) => a.id == b.id,
                        (sourceItem: MessageSummary, targetItem: MessageSummary) => {
                            targetItem.isUnread = sourceItem.isUnread;
                            targetItem.isRelayed = sourceItem.isRelayed;
                        }
                    );
                }

                if (includeNotifications) {
                    await this.messageNotificationManager?.refresh(!this.initialMailboxLoadDone);
                }

                if (this.pendingSelectMessageAfterRefresh) {
                    this.selectMessage(this.pendingSelectMessageAfterRefresh);
                    this.pendingSelectMessageAfterRefresh = null;
                }
                
                // On initial load, select message from URL if specified
                if (this.isInitialLoad) {
                    const messageId = this.$route.params.message as string | undefined;
                    if (messageId) {
                        const message = this.messages.find(m => m.id === messageId);
                        if (message) {
                            this.suppressRouteUpdate = true;
                            this.selectMessage(message);
                            this.suppressRouteUpdate = false;
                        }
                    }
                }

                this.initialMailboxLoadDone = true;
                this.lastSort = sortColumn;
                this.lastSortDescending = sortDescending;
                await this.refreshCounts();
            } catch (e: any) {
                if (!this.tryShowCriteriaErrors(e)) {
                    this.error = e;
                }
            } finally {
                if (!silent) this.loading = false;
                unlock();
            }
        }

        async sort(sortOptions: { prop: string, order: string }) {
            let descending: boolean = true;
            if (sortOptions.order === "ascending") {
                descending = false;
            }

            if (
                this.selectedSortColumn != sortOptions.prop ||
                this.selectedSortDescending != descending
            ) {
                this.selectedSortColumn = sortOptions.prop || "receivedDate";
                this.selectedSortDescending = descending;

                await this.refresh(false);
            }
        }

        // Method to update route with all current state (mailbox, message, filters)
        updateRouteWithCurrentState() {
            const router = getGlobalRouter();
            
            if (!router) {
                console.warn("Router not available");
                return;
            }
            
            // Only update route if we're currently on a messages route
            // This prevents the messagelist from overriding other tabs' routes on initial page load
            const currentPath = this.$route.path;
            if (!currentPath.startsWith('/messages') && currentPath !== '/') {
                return;
            }
            
            if (!this.selectedMailbox) {
                try {
                    router.replace({ path: '/messages' });
                } catch (e) {
                    console.error("Error updating route:", e);
                }
                return;
            }

            // Build the path
            let path = `/messages/mailbox/${encodeURIComponent(this.selectedMailbox)}`;
            if (this.selectedFolder) {
                path += `/folder/${encodeURIComponent(this.selectedFolder)}`;
            }
            if (this.selectedmessage) {
                path += `/message/${this.selectedmessage.id}`;
            }

            try {
                const result = router.replace({ path });
                // Handle the promise if it's returned
                if (result && typeof result.catch === 'function') {
                    result.catch((err: any) => {
                        // Ignore navigation cancelled errors
                        if (err && err.name !== 'NavigationDuplicated' && err.type !== 16) {
                            console.error("Error updating route:", err);
                        }
                    });
                }
            } catch (e) {
                console.error("Error updating route:", e);
            }
        }

        async mounted() {
            this.loading = true;
            await this.refresh(true, false);
            this.isInitialLoad = false;
        }

        @Watch("$route")
        onRouteChanged(newRoute: any, oldRoute: any) {
            // Handle route changes (e.g., browser back/forward)
            const newMailbox = newRoute.params.mailbox as string | undefined;
            const oldMailbox = oldRoute.params.mailbox as string | undefined;
            const newMessageId = newRoute.params.message as string | undefined;
            const oldMessageId = oldRoute.params.message as string | undefined;
            const newFolder = newRoute.params.folder as string | undefined;
            const oldFolder = oldRoute.params.folder as string | undefined;
            
            this.suppressRouteUpdate = true;
            
            // Handle mailbox change
            if (newMailbox !== oldMailbox) {
                const decodedMailbox = newMailbox ? decodeURIComponent(newMailbox) : null;
                
                // Only update if the mailbox actually exists and is different from current selection
                if (decodedMailbox && this.availableMailboxes) {
                    const mailbox = this.availableMailboxes.find(m => m.name === decodedMailbox);
                    if (mailbox && mailbox.name !== this.selectedMailbox) {
                        this.selectedMailbox = mailbox.name;
                    }
                }
            }
            
            // Handle folder change
            if (newFolder !== oldFolder) {
                this.selectedFolder = newFolder ?? "INBOX";
            }
            
            // Handle message selection change
            if (newMessageId !== oldMessageId) {
                if (newMessageId) {
                    // Select the message if it exists in current list
                    const message = this.messages.find(m => m.id === newMessageId);
                    if (message && message.id !== this.selectedmessage?.id) {
                        this.selectMessage(message);
                    }
                } else if (this.selectedmessage) {
                    // Clear selection
                    this.handleCurrentChange(null);
                }
            }
            
            // Filters are not stored in URL, so no query parameter handling needed
            
            this.suppressRouteUpdate = false;
        }

        @Watch("connection")
        async onConnectionChanged() {
            if (this.connection) {
                this.connection.on("messageschanged", async () => {
                    await this.refresh(true, true);
                });
                this.connection.on("folderschanged", async (mailbox: string) => {
                    if (mailbox === this.selectedMailbox) {
                        await this.loadFolders();
                    }
                });
                this.connection.onServerChanged(async () => {
                    await this.refresh(true, true);
                });
                this.connection.on("mailboxeschanged", async () => {
                    await this.refresh(false, true);
                });
                this.connection.addOnConnectedCallback(() => {
                    this.refresh(true, true);
                });
            }
        }
    }


    export default toNative(MessageList)
</script>
