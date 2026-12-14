<template>
    <el-dialog :model-value="modelValue" @update:model-value="$emit('update:modelValue', $event)"
               :title="`O programie ${branding.productName}`" width="640px" append-to-body id="about-dialog">
        <div id="about-dialog-content">
            <p><strong v-text="branding.productName"></strong><span v-if="version"> {{ version }}</span></p>
            <p>
                A controlled mail server for testing (mail sink) with user accounts and access rules.
            </p>
            <p id="about-attribution">
                This program is based on the project
                <a :href="branding.upstreamUrl" target="_blank" rel="noopener noreferrer" v-text="branding.upstreamName"></a>,
                released under the {{ branding.upstreamLicense }} license. The authors of
                {{ branding.upstreamName }} are not responsible for this version and do not endorse it.
            </p>
            <p>Full license text (also included in the installation package as <code>LICENSE.md</code>):</p>
            <pre id="about-license" class="about-license" v-text="licenseText"></pre>
        </div>
    </el-dialog>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import branding from "@/branding";
    import licenseText from "../../../../LICENSE.md?raw";

    /** Etap 16 (ADR-044): nazwa produktu, atrybucja smtp4dev i pełny tekst licencji BSD 3-Clause. */
    export default defineComponent({
        name: "AboutDialog",
        props: {
            modelValue: { type: Boolean, required: true },
            version: { type: String, default: "" },
        },
        emits: ["update:modelValue"],
        data() {
            return { branding, licenseText };
        },
    });
</script>

<style>
    .about-license {
        max-height: 280px;
        overflow: auto;
        white-space: pre-wrap;
        font-size: 0.8em;
        padding: 8px;
        border: 1px solid var(--el-border-color);
        border-radius: 4px;
    }
</style>
