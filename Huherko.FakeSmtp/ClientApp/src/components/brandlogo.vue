<template>
    <span class="brandlogo">
        <img v-if="branding.logoUrl" :src="branding.logoUrl" :height="height" class="logo brandlogo-custom" :alt="branding.productName" />
        <span v-else-if="branding.isCustomName" class="brandlogo-name" :style="{ lineHeight: height + 'px', fontSize: Math.round(height * 0.6) + 'px' }">{{ branding.productName }}</span>
        <img v-else :src="dark ? './logo-dark.svg' : './logo.svg'" :height="height" class="logo" :alt="branding.productName" />
    </span>
</template>

<script lang="ts">
    import { defineComponent } from "vue";
    import branding from "@/branding";

    /** Logo w nagłówku i na stronie logowania: własne logo, w jego braku własna nazwa tekstem, w jego braku logo domyślne (ADR-069). */
    export default defineComponent({
        name: "BrandLogo",
        props: {
            height: { type: Number, default: 35 },
            dark: { type: Boolean, default: false },
        },
        data() {
            return { branding };
        },
    });
</script>

<style scoped>
    .brandlogo { display: inline-flex; align-items: center; }
    .brandlogo-custom { max-width: 260px; object-fit: contain; }
    .brandlogo-name { font-weight: 600; color: var(--el-text-color-primary); white-space: nowrap; max-width: 320px; overflow: hidden; text-overflow: ellipsis; }
</style>
