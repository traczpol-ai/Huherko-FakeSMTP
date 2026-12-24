<template>

    <div class="hfillpanel" v-loading="loading">

        <div class="toolbar">
            <el-select style="flex: 1 0 200px;" v-model="selectedViewportSizeName" filterable @change="viewportRotate=false">
                <el-option v-for="item in availableViewportSizes"
                           :key="item.name"
                           :label="item.name"
                           :value="item.name" />

                <template #prefix>
                    <el-icon><Monitor /></el-icon>
                </template>

            </el-select>
            <el-checkbox v-model="keepDevice" label="Remember device" title="Keep the selected device for other messages until you sign out" data-testid="preview-keep-device" />

            <el-select v-model="selectedPreviewColorScheme" style="flex: 0 0 170px;" aria-label="Preview colour scheme" data-testid="preview-color-scheme">
                <el-option v-for="item in previewColorSchemes" :key="item.value" :label="item.label" :value="item.value" />
            </el-select>
            <span v-if="darkModeForcedNow" class="preview-dark-mode-forced">Colours inverted</span>

            <el-switch v-model="viewportRotate" v-if="!selectedViewportSize.fill" active-text="Rotate" size="medium" />

            <el-select style="flex: 0 0 100px;" v-model="selectedZoomLevelName">
                <el-option v-for="item in availableZoomLevels"
                           :key="item.name"
                           :label="item.name"
                           :value="item.name" />

                <template #prefix>
                    <el-icon><ZoomOut /></el-icon>
                </template>

            </el-select>

        </div>

        <el-alert v-if="error" type="error">
            {{error.message}}

            <el-button v-on:click="refresh">Retry</el-button>
        </el-alert>
        <el-alert v-if="wasSanitized" type="warning">
            Message HTML was sanitized for display (scripts, frames, forms and remote content were removed).
            <el-button v-if="isAdministrator" type="danger" size="small" v-on:click="disableSanitization">Disable (DANGER!)</el-button>
        </el-alert>

        <div class="fill" style="display: flex; flex-direction: column; overflow: auto;">
           <!-- Etap 10c (ADR-011, ADR-029): niezaufany HTML w sandbox bez allow-scripts i allow-same-origin.
                allow-popups* tylko po to, by linki (target=_blank) otwierały się w nowej karcie po kliknięciu.
                This frame is the empty host page preview-frame.html with a policy of its own (utils/previewFrame.ts); the message
                is in the frame inside it, which has no allow-same-origin. No script runs in either of them. -->
           <div :style="frameBoxStyles">
               <iframe :class="htmlFrameClasses" :style="htmlFrameStyles" :src="previewHostUrl" @load="showInFrame" data-preview="host" sandbox="allow-same-origin allow-popups allow-popups-to-escape-sandbox" referrerpolicy="no-referrer" ref="htmlframe"></iframe>
           </div>
        </div>
    </div>
</template>
<script lang="ts">
    import type { CSSProperties } from "vue";
    import type HubConnectionManager from "@/HubConnectionManager";
    import { Component, Vue, Prop, Watch, toNative } from 'vue-facing-decorator'

    import MessagesController from "../ApiClient/MessagesController";
    import Message from "../ApiClient/Message";
    import { getCachedAccount } from "@/AccountState";
    import { deviceSizes, Brand } from 'device-sizes'
    import * as csstree from 'css-tree';
    import { PREVIEW_COLOR_SCHEMES, previewIsDark, previewFrameClasses, previewFrameColorScheme, previewFrameBackground, previewDeviceForMessage, darkModeForced } from './utils/previewColorScheme';
    import { previewHostUrl, showInPreviewHost } from './utils/previewFrame';
    import { messageDocument, metaContents, styleSheets } from './utils/messageDocument';
    import { buildViewportPresets } from './utils/viewportPresets';
    import { isPreviewDeviceKept, setPreviewDeviceKept } from './utils/previewDeviceLock';
    import ClientSettingsManager from "@/ApiClient/ClientSettingsManager";
    import type { PreviewColorScheme } from './utils/previewColorScheme';

    /** Message shown last by any preview in this page session; undefined right after a page load (see previewDeviceForMessage). */
    let lastPreviewMessageId: string | undefined = undefined;

    type ViewPortSize = {
        name: string
        fill?: boolean
        height?: number,
        width?: number
    }


    type ZoomLevel = {
        name: string,
        scale: number
    }

    @Component
    class MessageViewHtml extends Vue {
        @Prop({ default: null })
        connection: HubConnectionManager | null = null;

        @Prop({ default: null })
        message: Message | null | undefined;

        /** Show the text/plain body (escaped, in a <pre>) with the same toolbar: device size, colour scheme and zoom. */
        @Prop({ default: false })
        plainText: boolean = false;
        html: string | null = null;
        /** Czy prosić serwer o sanitizację. Dla użytkownika bez roli Administrator zawsze true (serwer i tak to wymusza). */
        enableSanitization = true;
        /** Czy HTML w `html` przeszedł sanitizację serwera (false tylko dla Administratora z wyłączoną sanitizacją). */
        htmlIsSanitized = true;
        sanitizedHtml: string | null = null;
        /** Document for the inner frame of the host page; shown again whenever the host page is loaded. */
        frameHtml = "";
        wasSanitized: boolean = false;
        emailSupportsDarkMode: boolean = false;

        @Prop()
        isDark = false;

        availableViewportSizes: ViewPortSize[] = buildViewportPresets(Object.values(deviceSizes).map(d => ({
            brand: Brand[d.brand], name: d.name, width: d.width, height: d.height, scale: d.scale
        })));
        selectedViewportSizeName = ClientSettingsManager.getStoredSettings()?.previewDevice ?? "Normal";
        viewportRotate = false;
        keepDeviceValue = isPreviewDeviceKept();
        // The chosen scheme is stored in the client settings (browser) and kept when another message is selected.
        previewColorScheme: PreviewColorScheme = this.loadStoredScheme();
        previewColorSchemes = PREVIEW_COLOR_SCHEMES;

        availableZoomLevels: ZoomLevel[] = [{ name: "150%", scale: 1.5 }, { name: "125%", scale: 1.25 }, { name: "100%", scale: 1 }, { name: "75%", scale: 0.75 }, { name: "50%", scale: 0.5 }]
        selectedZoomLevelName = "100%";

        get keepDevice(): boolean {
            return this.keepDeviceValue;
        }

        set keepDevice(value: boolean) {
            this.keepDeviceValue = value;
            setPreviewDeviceKept(value);
        }

        get selectedViewportSize(): ViewPortSize {
            return this.availableViewportSizes.find(s => s.name == this.selectedViewportSizeName) ?? this.availableViewportSizes[0];
        }

        get selectedZoomLevel(): ZoomLevel {
            return this.availableZoomLevels.find(s => s.name == this.selectedZoomLevelName) ?? this.availableZoomLevels[0];
        }

        private loadStoredScheme(): PreviewColorScheme {
            const stored = ClientSettingsManager.getStoredSettings()?.previewColorScheme;
            return PREVIEW_COLOR_SCHEMES.some(s => s.value === stored) ? stored as PreviewColorScheme : "auto";
        }

        /** Viewport (CSS px) of the framed device, rotation applied; undefined for "Normal". */
        get frameViewport(): { width: number, height: number } | null {
            const v = this.selectedViewportSize;
            if (v.fill) return null;
            const w = v.width ?? 0, h = v.height ?? 0;
            return this.viewportRotate ? { width: h, height: w } : { width: w, height: h };
        }

        /** Zoom is applied with a transform on the iframe; this box has the scaled size so that the scroll area is exact. */
        get frameBoxStyles(): CSSProperties {
            const vp = this.frameViewport;
            if (!vp) return { display: 'flex', flexDirection: 'column', flex: '1 1 auto', minHeight: 0 };
            const border = 10, k = this.selectedZoomLevel.scale;
            return {
                width: `${(vp.width + border) * k}px`,
                height: `${(vp.height + border) * k}px`,
                flex: '0 0 auto',
                margin: '0 auto', // not align-self:center: centring a wider box makes its left part unreachable by scrolling
            };
        }

        get htmlFrameStyles() {
            const vp = this.frameViewport;
            const cs = previewFrameColorScheme(this.selectedPreviewColorScheme);
            const bg = previewFrameBackground(this.selectedPreviewColorScheme, this.emailSupportsDarkMode);
            const scheme = { ...(cs ? { 'color-scheme': cs } : {}), ...(bg ? { 'background-color': bg } : {}) };
            if (!vp) {
                return { ...scheme, border: '0', 'align-self': 'stretch', 'flex-grow': 1, 'flex-shrink': 0, width: '100%' };
            }
            return {
                ...scheme,
                border: '5px solid black',
                width: `${vp.width}px`,
                height: `${vp.height}px`,
                'flex-shrink': 0,
                'transform-origin': 'top left',
                transform: `scale(${this.selectedZoomLevel.scale})`,
            };
        }

        get selectedPreviewColorScheme(): PreviewColorScheme {
            return this.previewColorScheme;
        }

        set selectedPreviewColorScheme(value: PreviewColorScheme) {
            this.previewColorScheme = value;
            ClientSettingsManager.updateClientSettings({ previewColorScheme: value });
        }

        get previewIsDarkNow(): boolean {
            return previewIsDark(this.selectedPreviewColorScheme, this.isDark);
        }

        get darkModeForcedNow(): boolean {
            return darkModeForced(this.selectedPreviewColorScheme, this.isDark, this.emailSupportsDarkMode);
        }

        get htmlFrameClasses() {
            return {
                'htmlview': true,
                'supports-dark-mode': this.emailSupportsDarkMode,
                ...previewFrameClasses(this.selectedPreviewColorScheme, this.isDark)
            };
        }


        error: Error | null = null;
        loading = false;


        @Watch("message")
        async onMessageChanged(value: Message | null) {

            this.html = "";
            this.applyDeviceForMessage(value);
            await this.refresh();

        }

        @Watch("selectedViewportSizeName")
        onViewportSizeChanged(value: string) {
            ClientSettingsManager.updateClientSettings({ previewDevice: value });
        }

        /** The stored device survives a page refresh; another message than the last shown one starts at Normal. */
        private applyDeviceForMessage(message: Message | null | undefined) {
            if (!message) return;
            const stored = ClientSettingsManager.getStoredSettings()?.previewDevice;
            this.selectedViewportSizeName = previewDeviceForMessage(stored, this.availableViewportSizes.map(v => v.name), lastPreviewMessageId, message.id, this.keepDevice);
            this.viewportRotate = false;
            lastPreviewMessageId = message.id;
        }

        @Watch("html")
        async onHtmlChanged() {
            this.updateIframe();
        }

        @Watch("selectedPreviewColorScheme")
        onPreviewColorSchemeChanged() {
            this.updateIframe();
        }

        @Watch("isDark")
        async onIsDarkChanged() {
            this.updateIframe();
        }

        get isAdministrator(): boolean {
            return getCachedAccount()?.isAdministrator === true;
        }

        private updateIframe() {
            this.sanitizedHtml = "";
            this.emailSupportsDarkMode = false; // Reset first

            if (this.html) {
                // Etap 10c: sanitizacja odbywa się na serwerze (MessageHtmlSanitizer); tu HTML jest już bezpieczny
                // albo Administrator świadomie poprosił o oryginał.
                this.sanitizedHtml = this.html;
                this.emailSupportsDarkMode = this.detectDarkModeSupport(this.html);
                this.updateDarkMode();
            }

        }

        /**
         * Etap 10c: CSP wstrzykiwane jako pierwszy element head dokumentu w iframe (srcdoc). Po sanitizacji blokuje
         * wszystkie zdalne zasoby; obrazy tylko z tego serwera (części cid:) i data:. Bez sanitizacji (Administrator)
         * zdalne obrazy i style są dozwolone, ale skrypty, ramki, wtyczki i formularze nadal nie.
         */
        private buildContentSecurityPolicy(): string {
            const origin = window.location.origin;
            if (this.htmlIsSanitized) {
                return `default-src 'none'; img-src ${origin} data:; style-src 'unsafe-inline'; font-src ${origin} data:; frame-src 'none'; form-action 'none'; script-src 'none'; object-src 'none'`;
            }
            return `default-src * data: 'unsafe-inline'; script-src 'none'; object-src 'none'; frame-src 'none'; child-src 'none'; form-action 'none'`;
        }

        private updateDarkMode() {
            // For an email with dark styles of its own the scheme of the preview overrides the one in the email.
            const colorScheme = !this.emailSupportsDarkMode ? null
                : this.selectedPreviewColorScheme === 'light' ? 'light' : (this.previewIsDarkNow ? 'dark light' : 'light dark');
            this.frameHtml = this.sanitizedHtml
                ? messageDocument(this.sanitizedHtml, { policy: this.buildContentSecurityPolicy(), dark: this.previewIsDarkNow, colorScheme })
                : "";
            this.showInFrame();
        }

        /** Without the sanitiser (administrators only) the host page is loaded with the policy that allows remote images. */
        get previewHostUrl(): string {
            return previewHostUrl(!this.htmlIsSanitized);
        }

        /** Runs after a change of the message or the scheme and after every load of the host page. */
        showInFrame() {
            showInPreviewHost(this.$refs.htmlframe as HTMLIFrameElement | undefined, this.frameHtml, this.previewIsDarkNow ? 'dark' : 'light', !this.htmlIsSanitized);
        }

        private detectDarkModeSupport(html: string): boolean {
            const inMeta = [...metaContents(html, 'supported-color-schemes'), ...metaContents(html, 'color-scheme')]
                .some(content => this.parseColorSchemeValues(content).includes('dark'));
            return inMeta || styleSheets(html).some(css => this.parseCSSForDarkModeQueries(css));
        }

        private parseColorSchemeValues(content: string): string[] {
            if (!content) return [];

            // Split by both spaces and commas, trim each value, and filter out empty values
            return content
                .split(/[\s,]+/)
                .map(value => value.trim().toLowerCase())
                .filter(value => value.length > 0);
        }

        private parseCSSForDarkModeQueries(cssText: string): boolean {
            if (!cssText) return false;

            try {
                // Try css-tree parsing as a secondary check
                const ast = csstree.parse(cssText, { parseRulePrelude: false });

                let foundDarkModeQuery = false;

                csstree.walk(ast, function (node) {
                    if (node.type === 'Atrule' && node.name === 'media') {
                        const mediaQueryText = (node.prelude ? csstree.generate(node.prelude) : "");
                        if (mediaQueryText.includes('prefers-color-scheme') && mediaQueryText.includes('dark')) {
                            foundDarkModeQuery = true;
                        }
                    }
                });

                return foundDarkModeQuery;
            } catch (error) {
                console.warn('Error parsing CSS with css-tree, falling back to simple text search:', error);
                // Fallback: simple text search for dark mode media queries
                return cssText.includes('@media') && 
                       cssText.includes('prefers-color-scheme') && 
                       cssText.includes('dark');
            }
        }

        private serverChangedHandler: (() => void) | null = null;

        private async readSanitizationSetting(): Promise<boolean> {
            // Wyłączenie sanitizacji działa tylko dla Administratora (serwer ignoruje je dla pozostałych).
            if (!this.connection || !this.isAdministrator) {
                return true;
            }
            return !(await this.connection.getServer()).disableMessageSanitisation;
        }

        @Watch("connection")
        async onConnectionChanged() {
            if (this.connection) {
                this.enableSanitization = await this.readSanitizationSetting();
                
                // Remove any existing handler first to avoid duplicates
                if (this.serverChangedHandler) {
                    // Note: We don't have a way to remove handlers yet, but we prevent duplicates
                    // by only setting the handler once
                }
                
                // Create new handler
                this.serverChangedHandler = async () => {
                    const newSetting = await this.readSanitizationSetting();
                    if (newSetting !== this.enableSanitization) {
                        this.enableSanitization = newSetting;
                        await this.refresh();
                    }
                };
                
                this.connection.onServerChanged(this.serverChangedHandler);
                
                // Re-load HTML with the correct sanitization setting
                await this.refresh();
            }
        }

        async refresh() {

            this.error = null;
            this.loading = true;
            this.html = null;
            this.wasSanitized = false;


            try {
                if (this.message != null) {
                    if (this.plainText) {
                        const text = await new MessagesController().getMessagePlainText(this.message.id);
                        const escaped = text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
                        this.htmlIsSanitized = true;
                        this.html = `<!DOCTYPE html><html><head><meta charset="utf-8"></head><body><pre style="white-space: pre-wrap; margin: 8px;">${escaped}</pre></body></html>`;
                        return;
                    }
                    const result = await new MessagesController().getMessageHtmlForDisplay(this.message.id, this.enableSanitization);
                    this.htmlIsSanitized = result.sanitized;
                    this.wasSanitized = result.sanitized && result.modified;
                    this.html = result.html;
                }
            } catch (e: any) {
                this.error = e;
            } finally {
                this.loading = false;
            }
        }

        async created() {
            this.applyDeviceForMessage(this.message);
            // Initialize sanitization setting if connection is already available
            if (this.connection) {
                this.enableSanitization = await this.readSanitizationSetting();
                // Since connection is already available, we need to manually call onConnectionChanged
                // to register the server change callback
                await this.onConnectionChanged();
            } else {
                this.refresh();
            }
        }

        async destroyed() {

        }

        async disableSanitization() {
            if (!this.isAdministrator) {
                return;
            }
            this.enableSanitization = false;
            await this.refresh();
        }
    }

    export default toNative(MessageViewHtml)
</script>