<template>
    <el-container class="fill hfillpanel">
        <el-header height="35" style="display:flex; flex-wrap:wrap; align-items: end; column-gap: 12px;">
            <div style="flex: 0 0 content">
                <a :href="homeUrl" id="logo-home-link" :title="`${branding.productName}: strona główna tej instancji`">

                    <UseDark v-slot="{ isDark }">
                        <brandlogo :height="35" :dark="isDark" />
                    </UseDark>
                </a>
            </div>

            <VersionInfo style="flex: 1 1 content; align-self: center;"></VersionInfo>

            <UseDark v-slot="{ isDark, toggleDark }">
                <el-button style="font-size: 1.7em; padding: 6px;" circle :icon="isDark ? 'sunny' : 'moon'" @click="toggleDark()" />
            </UseDark>

            <hubconnstatus style="flex: 1 1 content" :connection="connection"></hubconnstatus>
            <serverstatus style="flex: 0 1 content" :connection="connection" :can-configure="isAdministrator" v-on:showsettings="showSettings(true)">
            </serverstatus>
            <el-dropdown style="flex: 0 0 content;" trigger="click" @command="handleMenuCommand">
                <el-button style="font-size: 1.7em; padding: 6px;" circle icon="more" />

                <template #dropdown>
                    <el-dropdown-menu>
                        <el-dropdown-item icon="Connection" command="api">API (Swagger)</el-dropdown-item>
                        <el-dropdown-item icon="Operation" command="apibrowser" id="apibrowser-menuitem">API browser</el-dropdown-item>
                        <el-dropdown-item icon="Notebook" command="wiki" id="wiki-menuitem">Wiki (user guide)</el-dropdown-item>
                        <el-dropdown-item v-if="isAdministrator" icon="Notebook" command="wikiadmin" id="wikiadmin-menuitem">Wiki (administrator guide)</el-dropdown-item>
                        <el-dropdown-item icon="QuestionFilled" command="help">Help</el-dropdown-item>
                        <el-dropdown-item icon="Service" command="issues" id="report-problem-menuitem">Zgłoś problem</el-dropdown-item>
                        <el-dropdown-item icon="InfoFilled" command="about" id="about-menuitem">About</el-dropdown-item>
                        <el-dropdown-item v-if="accountName" icon="Lock" command="changepassword" divided>Change password</el-dropdown-item>
                        <el-dropdown-item v-if="accountName" icon="Key" command="apitokens" id="apitokens-menuitem">API tokens</el-dropdown-item>
                        <el-dropdown-item v-if="accountName" icon="SwitchButton" command="logout" id="logout-menuitem">Sign out ({{ accountName }})</el-dropdown-item>
                    </el-dropdown-menu>
                </template>
            </el-dropdown>
        </el-header>
        <apitokens v-if="accountName" v-model="apiTokensVisible" />
        <aboutdialog v-model="aboutVisible" />
        <settingsdialog v-if="isAdministrator" v-model="settingsVisible" :connection="connection" v-on:closed="showSettings(false)" />
        <el-main class="fill vfillpanel">
            <el-tabs id="maintabs" class="fill" v-model="topTabId" type="border-card">
                <el-tab-pane label="Messages" name="messages" class="vfillpanel">
                    <template #label>
                        <span>
                            <el-icon><message /></el-icon> Messages
                        </span>
                    </template>

                    <splitpanes class="default-theme fill" @resize="messageListPaneSize = $event[0].size">

                        <pane class="hfillpanel" :size="messageListPaneSize" :min-size="20">
                            <messagelist class="fill" @selected-message-changed="selectedMessageChanged"
                                         :connection="connection" />
                        </pane>
                        <pane class="hfillpanel" :size="100 - messageListPaneSize" :min-size="20">
                            <messageview class="fill" :connection="connection" v-bind:message-summary="selectedMessage" />
                        </pane>
                    </splitpanes>
                </el-tab-pane>

                <el-tab-pane v-if="isAdministrator" label="Access" name="group-access" class="vfillpanel" id="group-access-tab">
                    <template #label>
                        <el-dropdown trigger="click" @command="selectTab" class="group-dropdown">
                            <span class="group-label">
                                <el-icon><user /></el-icon> Access <span class="group-current">{{ groupSuffix('access') }}</span> <el-icon class="el-icon--right"><arrow-down /></el-icon>
                            </span>
                            <template #dropdown>
                                <el-dropdown-menu>
                                    <el-dropdown-item command="users" id="menu-users" :class="{ 'is-active-item': activeTabId === 'users' }">Users</el-dropdown-item>
                                    <el-dropdown-item command="usergroups" id="menu-usergroups" :class="{ 'is-active-item': activeTabId === 'usergroups' }">User groups</el-dropdown-item>
                                    <el-dropdown-item command="objectgroups" id="menu-objectgroups" :class="{ 'is-active-item': activeTabId === 'objectgroups' }">Object groups</el-dropdown-item>
                                </el-dropdown-menu>
                            </template>
                        </el-dropdown>
                    </template>
                    <el-tabs id="group-access-tabs" class="fill group-tabs" v-model="activeTabId" type="card">
                        <el-tab-pane v-if="isAdministrator" label="Users" name="users" class="vfillpanel" id="users-tab">
                            <template #label>
                                <span id="users-tab-label">
                                    <el-icon><user /></el-icon> Users
                                </span>
                            </template>
                            <useradmin v-if="activeTabId === 'users'" class="fill" />
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="User groups" name="usergroups" class="vfillpanel" id="usergroups-tab">
                            <template #label>
                                <span id="usergroups-tab-label">
                                    <el-icon><user-filled /></el-icon> User groups
                                </span>
                            </template>
                            <usergroups v-if="activeTabId === 'usergroups'" embedded class="fill" />
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="Object groups" name="objectgroups" class="vfillpanel" id="objectgroups-tab">
                            <template #label>
                                <span id="objectgroups-tab-label">
                                    <el-icon><collection /></el-icon> Object groups
                                </span>
                            </template>
                            <aclobjects v-if="activeTabId === 'objectgroups'" embedded class="fill" />
                        </el-tab-pane>
                    </el-tabs>
                </el-tab-pane>

                <el-tab-pane v-if="isAdministrator" label="Monitoring" name="group-monitoring" class="vfillpanel" id="group-monitoring-tab">
                    <template #label>
                        <el-dropdown trigger="click" @command="selectTab" class="group-dropdown">
                            <span class="group-label">
                                <el-icon><monitor /></el-icon> Monitoring <span class="group-current">{{ groupSuffix('monitoring') }}</span> <el-icon class="el-icon--right"><arrow-down /></el-icon>
                            </span>
                            <template #dropdown>
                                <el-dropdown-menu>
                                    <el-dropdown-item command="sessions" id="menu-sessions" :class="{ 'is-active-item': activeTabId === 'sessions' }">Sessions</el-dropdown-item>
                                    <el-dropdown-item command="serverlog" id="menu-serverlog" :class="{ 'is-active-item': activeTabId === 'serverlog' }">Server Log</el-dropdown-item>
                                    <el-dropdown-item command="audit" id="menu-audit" :class="{ 'is-active-item': activeTabId === 'audit' }">Audit</el-dropdown-item>
                                    <el-dropdown-item command="diagnostics" id="menu-diagnostics" :class="{ 'is-active-item': activeTabId === 'diagnostics' }">Diagnostics</el-dropdown-item>
                                </el-dropdown-menu>
                            </template>
                        </el-dropdown>
                    </template>
                    <el-tabs id="group-monitoring-tabs" class="fill group-tabs" v-model="activeTabId" type="card">
                        <el-tab-pane v-if="isAdministrator" label="Sessions" name="sessions" class="vfillpanel">
                            <template #label>
                                <span>
                                    <el-icon><monitor /></el-icon> Sessions
                                </span>
                            </template>


                            <splitpanes class="default-theme fill" @resize="sessionListPaneSize = $event[0].size">

                                <pane class="vfillpanel" :size="sessionListPaneSize">
                                    <sessionlist class="fill" @selected-session-changed="selectedSessionChanged"
                                                 :connection="connection" />
                                </pane>

                                <pane class="vfillpanel" :size="100 - sessionListPaneSize">
                                    <sessionview class="fill" v-bind:session-summary="selectedSession" />
                                </pane>
                            </splitpanes>
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="Server Log" name="serverlog" class="vfillpanel">
                            <template #label>
                                <span>
                                    <el-icon><document /></el-icon> Server Log
                                </span>
                            </template>
                            <serverlog class="fill" :connection="connection" />
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="Audit" name="audit" class="vfillpanel" id="audit-tab">
                            <template #label>
                                <span id="audit-tab-label">
                                    <el-icon><tickets /></el-icon> Audit
                                </span>
                            </template>
                            <auditlog v-if="activeTabId === 'audit'" class="fill" />
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="Diagnostics" name="diagnostics" class="vfillpanel" id="diagnostics-tab">
                            <template #label>
                                <span id="diagnostics-tab-label">
                                    <el-icon><monitor /></el-icon> Diagnostics
                                </span>
                            </template>
                            <diagnostics v-if="activeTabId === 'diagnostics'" class="fill" />
                        </el-tab-pane>
                    </el-tabs>
                </el-tab-pane>

                <el-tab-pane v-if="isAdministrator" label="Server settings" name="group-server" class="vfillpanel" id="group-server-tab">
                    <template #label>
                        <el-dropdown trigger="click" @command="selectTab" class="group-dropdown">
                            <span class="group-label">
                                <el-icon><setting /></el-icon> Server settings <span class="group-current">{{ groupSuffix('server') }}</span> <el-icon class="el-icon--right"><arrow-down /></el-icon>
                            </span>
                            <template #dropdown>
                                <el-dropdown-menu>
                                    <el-dropdown-item command="listeners" id="menu-listeners" :class="{ 'is-active-item': activeTabId === 'listeners' }">Listeners</el-dropdown-item>
                                    <el-dropdown-item command="tlscertificate" id="menu-tlscertificate" :class="{ 'is-active-item': activeTabId === 'tlscertificate' }">TLS certificate</el-dropdown-item>
                                    <el-dropdown-item command="entra" id="menu-entra" :class="{ 'is-active-item': activeTabId === 'entra' }">Entra ID</el-dropdown-item>
                                    <el-dropdown-item command="branding" id="menu-branding" :class="{ 'is-active-item': activeTabId === 'branding' }">Branding</el-dropdown-item>
                                    <el-dropdown-item command="exportaccess" id="menu-exportaccess" :class="{ 'is-active-item': activeTabId === 'exportaccess' }">Export access</el-dropdown-item>
                                    <el-dropdown-item command="relayrules" id="menu-relayrules" :class="{ 'is-active-item': activeTabId === 'relayrules' }">Relay rules</el-dropdown-item>
                                </el-dropdown-menu>
                            </template>
                        </el-dropdown>
                    </template>
                    <el-tabs id="group-server-tabs" class="fill group-tabs" v-model="activeTabId" type="card">
                        <el-tab-pane v-if="isAdministrator" label="Listeners" name="listeners" class="vfillpanel" id="listeners-tab">
                            <template #label>
                                <span id="listeners-tab-label">
                                    <el-icon><connection /></el-icon> Listeners
                                </span>
                            </template>
                            <listeneradmin v-if="activeTabId === 'listeners'" class="fill" :connection="connection" />
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="TLS certificate" name="tlscertificate" class="vfillpanel" id="tlscertificate-tab">
                            <template #label>
                                <span id="tlscertificate-tab-label">
                                    <el-icon><lock /></el-icon> TLS certificate
                                </span>
                            </template>
                            <tlscertificate v-if="activeTabId === 'tlscertificate'" class="fill" />
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="Entra ID" name="entra" class="vfillpanel" id="entra-tab">
                            <template #label>
                                <span id="entra-tab-label">
                                    <el-icon><lock /></el-icon> Entra ID
                                </span>
                            </template>
                            <entrasettings v-if="activeTabId === 'entra'" class="fill" />
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="Branding" name="branding" class="vfillpanel" id="branding-tab">
                            <template #label>
                                <span id="branding-tab-label">
                                    <el-icon><picture /></el-icon> Branding
                                </span>
                            </template>
                            <brandingsettings v-if="activeTabId === 'branding'" class="fill" />
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="Export access" name="exportaccess" class="vfillpanel" id="exportaccess-tab">
                            <template #label>
                                <span id="exportaccess-tab-label">
                                    <el-icon><lock /></el-icon> Export access
                                </span>
                            </template>
                            <exportpermissions v-if="activeTabId === 'exportaccess'" class="fill" />
                        </el-tab-pane>
                        <el-tab-pane v-if="isAdministrator" label="Relay rules" name="relayrules" class="vfillpanel" id="relayrules-tab">
                            <template #label>
                                <span id="relayrules-tab-label">
                                    <el-icon><promotion /></el-icon> Relay rules
                                </span>
                            </template>
                            <relayrules v-if="activeTabId === 'relayrules'" class="fill" />
                        </el-tab-pane>
                    </el-tabs>
                </el-tab-pane>

                <el-tab-pane label="Wiki" name="wiki" class="vfillpanel" id="wiki-tab">
                    <template #label>
                        <span id="wiki-tab-label">
                            <el-icon><notebook /></el-icon> Wiki
                        </span>
                    </template>
                    <wikipage v-if="activeTabId === 'wiki'" class="fill" />
                </el-tab-pane>

                <el-tab-pane label="API browser" name="apibrowser" class="vfillpanel" id="apibrowser-tab">
                    <template #label>
                        <span id="apibrowser-tab-label">
                            <el-icon><operation /></el-icon> API browser
                        </span>
                    </template>
                    <apibrowser v-if="activeTabId === 'apibrowser'" class="fill" />
                </el-tab-pane>
            </el-tabs>
        </el-main>
    </el-container>
</template>


<script lang="ts">


    import { UseDark } from '@vueuse/components'

    import { Component, Vue, toNative } from "vue-facing-decorator";
    import MessageSummary from "../../ApiClient/MessageSummary";
    import SessionSummary from "../../ApiClient/SessionSummary";
    import MessageList from "@/components/messagelist.vue";
    import MessageView from "@/components/messageview.vue";
    import SessionList from "@/components/sessionlist.vue";
    import SessionView from "@/components/sessionview.vue";
    import ServerLog from "@/components/serverlog.vue";
    import UserAdmin from "@/components/useradmin.vue";
    import ListenerAdmin from "@/components/listeneradmin.vue";
    import AuditLog from "@/components/auditlog.vue";
    import TlsCertificate from "@/components/tlscertificate.vue";
    import RelayRules from "@/components/relayrules.vue";
    import EntraSettings from "@/components/entrasettings.vue";
    import ExportPermissions from "@/components/exportpermissions.vue";
    import Diagnostics from "@/components/diagnostics.vue";
    import UserGroups from "@/components/usergroups.vue";
    import AclObjects from "@/components/aclobjects.vue";
    import BrandLogo from "@/components/brandlogo.vue";
    import BrandingSettings from "@/components/brandingsettings.vue";
    import WikiPage from "@/components/wiki.vue";
    import ApiBrowser from "@/components/apibrowser.vue";
    import VersionInfo from "@/components/versionInfo.vue";
    import HubConnectionManager from "@/HubConnectionManager";
    import AccountController from "@/ApiClient/AccountController";
    import { getCachedAccount, setAccount } from "@/AccountState";
    import ServerStatus from "@/components/serverstatus.vue";
    import SettingsDialog from "@/components/settingsdialog.vue";
    import ApiTokens from "@/components/apitokens.vue";
    import AboutDialog from "@/components/aboutdialog.vue";
    import branding from "@/branding";
    import HubConnectionStatus from "@/components/hubconnectionstatus.vue";
    import { Splitpanes, Pane } from 'splitpanes';
    import 'splitpanes/dist/splitpanes.css';
    import { ElIcon } from "element-plus";
    import { Watch } from "vue-facing-decorator";
    import { tabGroups, tabGroupOf, tabLabels } from "@/components/utils/tabGroups";

    @Component({
        components: {
            messagelist: MessageList,
            messageview: MessageView,
            sessionlist: SessionList,
            sessionview: SessionView,
            serverlog: ServerLog,
            useradmin: UserAdmin,
            listeneradmin: ListenerAdmin,
            auditlog: AuditLog,
            tlscertificate: TlsCertificate,
            relayrules: RelayRules,
            entrasettings: EntraSettings,
            exportpermissions: ExportPermissions,
            diagnostics: Diagnostics,
            usergroups: UserGroups,
            aclobjects: AclObjects,
            brandlogo: BrandLogo,
            brandingsettings: BrandingSettings,
            wikipage: WikiPage,
            apibrowser: ApiBrowser,
            hubconnstatus: HubConnectionStatus,
            serverstatus: ServerStatus,
            settingsdialog: SettingsDialog,
            apitokens: ApiTokens,
            aboutdialog: AboutDialog,
            splitpanes: Splitpanes,
            pane: Pane,
            VersionInfo,
            UseDark
        }
    })
    class Home extends Vue {
        activeTabId = "messages";

        // The administrator tabs are shown in three groups (menus); the group tab is
        // highlighted while any of its tabs is active. Routes and tab names are unchanged.
        get topTabId(): string {
            const group = tabGroupOf(this.activeTabId);
            return group ? `group-${group.id}` : this.activeTabId;
        }
        set topTabId(value: string) {
            if (value.startsWith("group-")) {
                const group = tabGroups.find(g => `group-${g.id}` === value);
                // Keep the current tab when it already belongs to the group.
                if (group && !group.tabs.includes(this.activeTabId)) {
                    this.activeTabId = this.lastTabInGroup[group.id] ?? group.tabs[0];
                }
            } else {
                this.activeTabId = value;
            }
        }
        groupSuffix(groupId: string): string {
            const group = tabGroups.find(g => g.id === groupId);
            if (!group || !group.tabs.includes(this.activeTabId)) return "";
            return ": " + (tabLabels[this.activeTabId] ?? this.activeTabId);
        }
        selectTab(tab: string) {
            this.activeTabId = tab;
        }
        lastTabInGroup: Record<string, string> = {};

        @Watch("activeTabId")
        rememberGroupTab(newTab: string) {
            const group = tabGroupOf(newTab);
            if (group) this.lastTabInGroup[group.id] = newTab;
        }
        selectedMessage: MessageSummary | null = null;
        selectedSession: SessionSummary | null = null;
        suppressRouteUpdate = false;

        connection: HubConnectionManager | null = null;

        settingsVisible: boolean = false;

        apiTokensVisible: boolean = false;

        aboutVisible: boolean = false;

        branding = branding;

        /** Strona główna bieżącej instancji (z uwzględnieniem BasePath), nie repozytorium na GitHubie. */
        get homeUrl(): string {
            return new URL("./", document.baseURI).href;
        }

        showSettings(visible: boolean) {
            this.settingsVisible = visible;
        }

        handleMenuCommand(command: string) {
            switch (command) {
                case "changepassword":
                    this.$router.push({ path: "/change-password", query: { redirect: this.$route.fullPath } });
                    break;
                case "apitokens":
                    this.apiTokensVisible = true;
                    break;
                case "logout":
                    this.logout();
                    break;
                case "api":
                    window.open("/api");
                    break;
                case "apibrowser":
                    this.$router.push("/api-browser");
                    break;
                case "wiki":
                    this.$router.push("/wiki/user");
                    break;
                case "wikiadmin":
                    this.$router.push("/wiki/admin");
                    break;
                case "help":
                    window.open(branding.helpUrl);
                    break;
                case "issues":
                    window.open(branding.issuesUrl, "_blank", "noopener,noreferrer");
                    break;
                case "about":
                    this.aboutVisible = true;
                    break;

                default:
                    break;
            }
        }

        selectedMessageChanged(selectedMessage: MessageSummary | null) {
            this.selectedMessage = selectedMessage;
        }


        selectedSessionChanged(selectedSession: SessionSummary | null) {
            this.selectedSession = selectedSession;
            
            // Update URL when session is selected
            if (!this.suppressRouteUpdate && this.activeTabId === 'sessions') {
                if (selectedSession) {
                    this.$router.push({ path: `/sessions/session/${selectedSession.id}` });
                } else {
                    this.$router.push({ path: '/sessions' });
                }
            }
        }

        @Watch("activeTabId")
        onActiveTabChanged(newTab: string) {
            // Update URL when tab changes
            if (!this.suppressRouteUpdate) {
                switch (newTab) {
                    case 'messages':
                        if (this.selectedMessage) {
                            // If a message is selected, let messagelist component handle the specific route
                            // But we need to ensure we navigate to messages first
                            if (!this.$route.path.startsWith('/messages/')) {
                                this.$router.push({ path: '/messages' });
                            }
                        } else {
                            // Navigate to base messages route if no message selected
                            if (!this.$route.path.startsWith('/messages')) {
                                this.$router.push({ path: '/messages' });
                            }
                        }
                        break;
                    case 'sessions':
                        if (this.selectedSession) {
                            this.$router.push({ path: `/sessions/session/${this.selectedSession.id}` });
                        } else {
                            // Don't override a more specific route with a less specific one
                            // This prevents clearing the session ID from the URL when the session
                            // hasn't been loaded yet on initial page load
                            if (!this.$route.path.startsWith('/sessions/session/')) {
                                this.$router.push({ path: '/sessions' });
                            }
                        }
                        break;
                    case 'serverlog':
                        this.$router.push({ path: '/serverlog' });
                        break;
                    case 'users':
                        this.$router.push({ path: '/users' });
                        break;
                    case 'usergroups':
                        this.$router.push({ path: '/user-groups' });
                        break;
                    case 'objectgroups':
                        this.$router.push({ path: '/object-groups' });
                        break;
                    case 'listeners':
                        this.$router.push({ path: '/listeners' });
                        break;
                    case 'tlscertificate':
                        this.$router.push({ path: '/tls-certificate' });
                        break;
                    case 'relayrules':
                        this.$router.push({ path: '/relay-rules' });
                        break;
                    case 'audit':
                        this.$router.push({ path: '/audit' });
                        break;
                    case 'diagnostics':
                        this.$router.push({ path: '/diagnostics' });
                        break;
                    case 'branding':
                        this.$router.push({ path: '/branding' });
                        break;
                    case 'wiki':
                        if (!this.$route.path.startsWith('/wiki/')) {
                            this.$router.push({ path: '/wiki/user' });
                        }
                        break;
                    case 'apibrowser':
                        this.$router.push({ path: '/api-browser' });
                        break;
                }
            }
        }

        @Watch("$route")
        onRouteChanged() {
            // Update active tab based on route
            const path = this.$route.path;
            this.suppressRouteUpdate = true;
            
            if (path.startsWith('/messages') || path === '/') {
                this.activeTabId = 'messages';
            } else if (path.startsWith('/sessions')) {
                this.activeTabId = 'sessions';
            } else if (path.startsWith('/serverlog') && this.isAdministrator) {
                this.activeTabId = 'serverlog';
            } else if (path.startsWith('/users') && this.isAdministrator) {
                this.activeTabId = 'users';
            } else if (path.startsWith('/user-groups') && this.isAdministrator) {
                this.activeTabId = 'usergroups';
            } else if (path.startsWith('/object-groups') && this.isAdministrator) {
                this.activeTabId = 'objectgroups';
            } else if (path.startsWith('/listeners') && this.isAdministrator) {
                this.activeTabId = 'listeners';
            } else if (path.startsWith('/tls-certificate') && this.isAdministrator) {
                this.activeTabId = 'tlscertificate';
            } else if (path.startsWith('/relay-rules') && this.isAdministrator) {
                this.activeTabId = 'relayrules';
            } else if (path.startsWith('/audit') && this.isAdministrator) {
                this.activeTabId = 'audit';
            } else if (path.startsWith('/diagnostics') && this.isAdministrator) {
                this.activeTabId = 'diagnostics';
            } else if (path.startsWith('/branding') && this.isAdministrator) {
                this.activeTabId = 'branding';
            } else if (path.startsWith('/wiki/')) {
                this.activeTabId = 'wiki';
            } else if (path.startsWith('/api-browser')) {
                this.activeTabId = 'apibrowser';
            }

            // Etap 4: zakładki administracyjne tylko dla roli Administrator (serwer i tak zwraca 403).
            if (!this.isAdministrator && ['sessions', 'serverlog', 'users', 'usergroups', 'objectgroups', 'listeners', 'tlscertificate', 'relayrules', 'audit', 'diagnostics', 'branding'].includes(this.activeTabId)) {
                this.activeTabId = 'messages';
            }
            
            this.suppressRouteUpdate = false;
        }

        get messageListPaneSize(): number {

            var storedValue = window.localStorage.getItem("messagelist-panelsize");
            if (storedValue) {
                return Number(storedValue);
            }

            // Preview pane (right) gets 50% of the window width by default; a size saved by the user wins.
            return 50;
        }

        set messageListPaneSize(value: number) {
            window.localStorage.setItem("messagelist-panelsize", value.toString());
        }

        get sessionListPaneSize(): number {

            var storedValue = window.localStorage.getItem("sessionlist-panelsize");
            if (storedValue) {
                return Number(storedValue);
            }

            return 40;
        }

        set sessionListPaneSize(value: number) {
            window.localStorage.setItem("sessionlist-panelsize", value.toString());
        }

        get isAdministrator(): boolean {
            return getCachedAccount()?.isAdministrator === true;
        }

        get accountName(): string | null {
            return getCachedAccount()?.userName ?? null;
        }

        async logout() {
            try {
                await new AccountController().logout();
            } finally {
                setAccount(null);
                window.location.hash = "#/login";
                window.location.reload();
            }
        }

        async mounted() {
            this.connection = new HubConnectionManager("hubs/notifications")
            this.connection.start();
            
            // Initialize tab from route on mount BEFORE data loads
            this.onRouteChanged();
        }

        destroyed() {
            if (this.connection) {
                this.connection.stop();
            }
        }

    }

    export default toNative(Home);
</script>
<style>
    /* Group menus: the nested tab bar scrolls on narrow screens are replaced by a dropdown. */
    #maintabs .group-tabs > .el-tabs__header { display: none; }
    #maintabs .group-label { display: inline-flex; align-items: center; cursor: pointer; }
    .el-dropdown-menu__item.is-active-item { font-weight: bold; color: var(--el-color-primary); }
</style>
