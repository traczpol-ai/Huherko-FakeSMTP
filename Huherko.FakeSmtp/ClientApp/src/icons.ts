import {App } from 'vue'
import { library } from "@fortawesome/fontawesome-svg-core";
import { faEnvelopeOpen, faCheckDouble } from "@fortawesome/free-solid-svg-icons";
import { faEnvelopeOpen as faEnvelopeOpenRegular, faEnvelope as faEnvelopeRegular } from "@fortawesome/free-regular-svg-icons";
import * as FontAwesomeIcons from "@fortawesome/vue-fontawesome";
import * as ElementPlusIconsVue from '@element-plus/icons-vue'

export default function useIcons(app: App) {
    // Ikony SVG rejestrujemy jawnie (bez @fortawesome/fontawesome-free/js/all.js, ~1,5 MB);
    // klasy "fas fa-..." w szablonach obsługuje CSS z webfontami.
    library.add(faEnvelopeOpen, faEnvelopeOpenRegular, faEnvelopeRegular, faCheckDouble);

    for (const [key, component] of Object.entries(FontAwesomeIcons)) {
        app.component(key, component)
    }

    for (const [key, component] of Object.entries(ElementPlusIconsVue)) {
        app.component(key, component)
    }
}

