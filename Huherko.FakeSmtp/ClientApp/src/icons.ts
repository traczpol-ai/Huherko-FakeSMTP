import {App } from 'vue'
import { config, library } from "@fortawesome/fontawesome-svg-core";
import "@fortawesome/fontawesome-svg-core/styles.css";
import { faEnvelopeOpen, faCheckDouble } from "@fortawesome/free-solid-svg-icons";
import { faEnvelopeOpen as faEnvelopeOpenRegular, faEnvelope as faEnvelopeRegular } from "@fortawesome/free-regular-svg-icons";
import * as FontAwesomeIcons from "@fortawesome/vue-fontawesome";
import * as ElementPlusIconsVue from '@element-plus/icons-vue'

// The library would add its styles as an inline <style>, which the Content-Security-Policy does not allow; they are imported above.
config.autoAddCss = false;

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

