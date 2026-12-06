<template>
    <div id="app-root" v-cloak class="vfillpanel">

        <router-view></router-view>

    </div>
</template>

<script lang="ts">
    import { Component, Vue, toNative } from "vue-facing-decorator";
    import '@fortawesome/fontawesome-free/css/all.css'
    import 'element-plus/theme-chalk/dark/css-vars.css'
    // Gotowy, skompilowany motyw element-plus. Wcześniej blok <style lang="scss"> kompilował przy
    // każdym buildzie całe źródła SCSS motywu (ok. 3 s pracy kompilatora Sass = ostrzeżenie Vite
    // PLUGIN_TIMINGS), a zmienne ustawiane przed @use nie miały żadnego wpływu na wynik,
    // więc CSS był taki sam jak ten plik.
    import 'element-plus/dist/index.css'


    @Component
    class LocalApp extends Vue {

    }

    export default toNative(LocalApp);
</script>
