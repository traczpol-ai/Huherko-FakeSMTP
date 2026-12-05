<template>
    <el-dialog :model-value="modelValue" @update:model-value="$emit('update:modelValue', $event)"
               :title="`O programie ${branding.productName}`" width="640px" append-to-body id="about-dialog">
        <div id="about-dialog-content">
            <p><strong v-text="branding.productName"></strong><span v-if="version"> {{ version }}</span></p>
            <p>
                Kontrolowany serwer pocztowy do testów (mail sink) z kontami użytkowników i regułami dostępu.
            </p>
            <p id="about-attribution">
                Program jest oparty na projekcie
                <a :href="branding.upstreamUrl" target="_blank" rel="noopener noreferrer" v-text="branding.upstreamName"></a>,
                udostępnionym na licencji {{ branding.upstreamLicense }}. Autorzy projektu
                {{ branding.upstreamName }} nie odpowiadają za tę wersję i jej nie popierają.
            </p>
            <p>Pełny tekst licencji (dołączony też do paczki instalacyjnej jako <code>LICENSE.md</code>):</p>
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
