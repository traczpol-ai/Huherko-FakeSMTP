// The Ace editor normally adds its styles as inline <style> elements, which the Content-Security-Policy of the panel does not allow.
// The same styles are imported here as files, and useStrictCSP stops the editor from adding its own. Import this next to VAceEditor.
import ace from "ace-builds/src-noconflict/ace";
import "ace-builds/css/ace.css";
import "ace-builds/css/theme/textmate.css"; // default theme, shown until the chosen one is set
import "ace-builds/css/theme/chrome.css";
import "ace-builds/css/theme/monokai.css";

ace.config.set("useStrictCSP", true);
