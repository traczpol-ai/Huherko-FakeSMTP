<template>
    <div class="branding">
        <el-alert v-for="(e, i) in errors" :key="i" type="error" show-icon :title="e" class="branding-alert" @close="errors = []" />
        <el-alert v-if="message" type="success" show-icon :title="message" class="branding-alert" @close="message = ''" />
        <el-alert v-if="view && !view.canEdit" type="warning" show-icon :closable="false" class="branding-alert" id="branding-readonly"
                  title="This instance keeps its settings read-only (no writable data directory), so branding cannot be changed here." />

        <div class="branding-body" v-loading="loading">
            <p class="branding-hint">
                Give this instance its own name and logo. They replace the default name in the header, the sign-in page, the browser tab and the About window.
                The smtp4dev attribution, licence and version information always stay visible. Settings are stored in the data directory and survive updates.
            </p>

            <el-form label-position="top" class="branding-form" @submit.prevent="saveName">
                <el-form-item label="Instance name" for="branding-name">
                    <el-input id="branding-name" v-model="name" :maxlength="60" show-word-limit :placeholder="view?.defaultProductName ?? 'Huherko FakeSMTP'"
                              :disabled="!canEdit" autocomplete="off" />
                </el-form-item>
                <el-button id="branding-save-name" type="primary" native-type="submit" :loading="busy" :disabled="!canEdit">Save name</el-button>
                <span class="branding-sub">Leave empty to use the default name.</span>
            </el-form>

            <el-divider />

            <div class="branding-logo">
                <h4>Logo</h4>
                <div class="branding-preview" id="branding-preview">
                    <img v-if="previewUrl" :src="previewUrl" alt="Logo preview" class="branding-preview-img" />
                    <span v-else class="branding-sub">No custom logo: the default logo is used{{ view?.isCustomName ? ' (the instance name is shown as text)' : '' }}.</span>
                </div>
                <input id="branding-file" ref="fileInput" type="file" accept="image/png,image/jpeg,image/svg+xml,.png,.jpg,.jpeg,.svg" :disabled="!canEdit" @change="onFile" />
                <div class="branding-sub">PNG, JPEG or SVG, at most {{ maxKb }} KB. SVG files are cleaned: scripts, external references and embedded content are removed.</div>
                <el-button id="branding-upload" type="primary" :loading="busy" :disabled="!canEdit || !file" @click="upload">Upload logo</el-button>
                <el-button id="branding-remove-logo" :disabled="!canEdit || !view?.hasLogo" @click="removeLogo">Remove logo</el-button>
            </div>

            <el-divider />
            <el-button id="branding-reset" type="danger" plain :disabled="!canEdit || !(view?.isCustomName || view?.hasLogo)" @click="reset">Restore default branding</el-button>
        </div>
    </div>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import { ElMessageBox } from "element-plus";
    import BrandingController, { BrandingView } from "@/ApiClient/BrandingController";
    import { applyBranding } from "@/branding";
    import { getErrorMessages } from "@/ApiClient/AccountController";

    /** Administrator: własna nazwa instancji i logo (ADR-071). */
    export default defineComponent({
        name: "BrandingSettings",
        data() {
            return {
                view: null as BrandingView | null,
                name: "",
                file: null as File | null,
                loading: false,
                busy: false,
                errors: [] as string[],
                message: "",
            };
        },
        computed: {
            canEdit(): boolean { return !!this.view?.canEdit; },
            maxKb(): number { return Math.round((this.view?.maxLogoBytes ?? 524288) / 1024); },
            previewUrl(): string | null { return this.view?.logoUrl ?? null; },
        },
        async mounted() {
            await this.refresh();
        },
        methods: {
            api() { return new BrandingController(); },
            adopt(view: BrandingView) {
                this.view = view;
                this.name = view.isCustomName ? view.productName ?? "" : "";
                applyBranding(view);
            },
            async refresh() {
                this.loading = true;
                try {
                    this.adopt(await this.api().get());
                } catch (e: any) {
                    this.errors = getErrorMessages(e, "Could not load the branding settings.");
                } finally {
                    this.loading = false;
                }
            },
            async run(action: () => Promise<BrandingView>, done: string) {
                this.busy = true;
                this.errors = [];
                this.message = "";
                try {
                    this.adopt(await action());
                    this.message = done;
                } catch (e: any) {
                    const list = e?.response?.data?.errors;
                    this.errors = Array.isArray(list) && list.length > 0 ? list : getErrorMessages(e, "The change could not be saved.");
                } finally {
                    this.busy = false;
                }
            },
            async saveName() { await this.run(() => this.api().setName(this.name), "Instance name saved."); },
            onFile(event: Event) {
                this.file = (event.target as HTMLInputElement).files?.[0] ?? null;
            },
            async upload() {
                if (!this.file) { return; }
                await this.run(() => this.api().uploadLogo(this.file as File), "Logo saved.");
                this.file = null;
                const input = this.$refs.fileInput as HTMLInputElement | undefined;
                if (input) { input.value = ""; }
            },
            async removeLogo() { await this.run(() => this.api().removeLogo(), "Logo removed."); },
            async reset() {
                try {
                    await ElMessageBox.confirm("Remove the custom name and logo and go back to the default branding?", "Restore default branding",
                        { confirmButtonText: "Restore", cancelButtonText: "Cancel", type: "warning" });
                } catch {
                    return;
                }
                await this.run(() => this.api().reset(), "Default branding restored.");
            },
        },
    });
</script>

<style scoped>
    .branding { padding: 8px; overflow: auto; }
    .branding-body { padding: 8px 4px; max-width: 640px; }
    .branding-alert { margin-bottom: 8px; }
    .branding-hint, .branding-sub { color: var(--el-text-color-secondary); font-size: 0.9em; }
    .branding-sub { margin-left: 8px; display: inline-block; }
    .branding-preview { margin: 8px 0; padding: 12px; border: 1px dashed var(--el-border-color); min-height: 50px; display: flex; align-items: center; }
    .branding-preview-img { max-height: 80px; max-width: 100%; object-fit: contain; }
    .branding-logo input[type="file"] { display: block; margin-bottom: 6px; }
</style>
