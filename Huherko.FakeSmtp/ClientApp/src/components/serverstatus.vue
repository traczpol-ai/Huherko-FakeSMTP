<template>
    <div v-loading="loading">
        <el-button v-if="server && server.isRunning" :disabled="!server || !server.settingsAreEditable" @click="stop" icon="circle-check" link :title="'Stop'+ ((!server || !server.settingsAreEditable) ? ' - Disabled by config' : '')"> SMTP server listening on port {{server.port}}</el-button>
        <el-button v-if="server && !server.isRunning && !server.exception" :disabled="!server || !server.settingsAreEditable" @click="start" icon="circle-close" type="danger" :title="'Start'+ ((!server || !server.settingsAreEditable) ? ' - Disabled by config' : '')"> SMTP server stopped</el-button>
        <el-button v-if="server && !server.isRunning && server.exception" :disabled="!server || !server.settingsAreEditable" @click="start" icon="circle-close" type="danger" :title="'Start'+ ((!server || !server.settingsAreEditable) ? ' - Disabled by config' : '')"> SMTP server error:<br />{{server.exception}}</el-button>
        <el-tag v-if="canConfigure && server" id="relay-state" :type="relayStateType" :title="relayStateTitle" effect="plain" style="cursor: pointer; margin: 0 6px;" @click="showSettings">{{ relayStateText }}</el-tag>
        <el-button v-if="canConfigure" style="font-size: 1.7em; padding: 6px;" circle icon="setting" title="Settings" @click="showSettings"></el-button>&nbsp;
    </div>

</template>

<script lang="ts">

    import { Component, Vue, Prop, Watch, toNative, Emit } from "vue-facing-decorator";
    import HubConnectionManager from "../HubConnectionManager";
    import { Mutex } from "async-mutex";
    import ServerController from "../ApiClient/ServerController";
    import Server from "../ApiClient/Server";

    @Component
    class ServerStatus extends Vue {

        @Prop({ default: null })
        connection: HubConnectionManager | null = null;

        /** Etap 4: ustawienia serwera tylko dla administratora. */
        @Prop({ default: false })
        canConfigure: boolean = false;

        error: Error | null = null;
        private mutex = new Mutex();
        loading: boolean = true;
        server: Server | null = null;

        async refresh(silent: boolean = false) {
            var unlock = await this.mutex.acquire();

            try {
                this.error = null;
                this.loading = !silent;

                this.server = await this.connection.getServer();
            } catch (e: any) {
                this.error = e;
            } finally {
                this.loading = false;
                unlock();
            }
        }

        /** Etap 10b (ADR-028): czytelny stan zewnętrznego relay dla administratora. */
        get relayStateText(): string {
            if (!this.server?.relayEnabled) return "External relay: OFF";
            return this.server.relayExternalDeliveryAllowed ? "External relay: ON" : "External relay: ON (no SMTP server)";
        }

        get relayStateType(): string {
            if (!this.server?.relayEnabled) return "success";
            return this.server.relayExternalDeliveryAllowed ? "danger" : "warning";
        }

        get relayStateTitle(): string {
            if (!this.server?.relayEnabled) return "No message leaves Huherko FakeSMTP: auto-relay, Relay, Reply and Compose are blocked. Change in Settings > Message Relay.";
            return this.server.relayExternalDeliveryAllowed
                ? `Messages can leave Huherko FakeSMTP via ${this.server.relaySmtpServer}:${this.server.relaySmtpPort}. Change in Settings > Message Relay.`
                : "External relay is allowed, but no relay SMTP server is configured, so nothing is sent.";
        }

        async stop() {
            let serverUpdate: Server = { ... this.server } as Server;
            serverUpdate.isRunning = false;

            await new ServerController().updateServer(serverUpdate);
        }

        async start() {
            let serverUpdate: Server = { ... this.server } as Server;
            serverUpdate.isRunning = true;
            await new ServerController().updateServer(serverUpdate);
        }

        async mounted() {
            await this.refresh();
        }

        @Watch("connection")
        onConnectionChanged() {
            if (this.connection) {
                this.connection.onServerChanged(async () => {
                    await this.refresh();
                });

                this.connection.addOnConnectedCallback(() => this.refresh());
            }
        }

        @Emit("showsettings")
        showSettings() {
            return;
        }
    }

    export default toNative(ServerStatus)
</script>