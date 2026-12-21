// Replacement for "ajv" in the client bundle (see vite.config.js, alias "ajv").
//
// html-validate uses Ajv only to validate its own configuration, rule options and element metadata
// against JSON schemas. Ajv compiles every schema with `new Function(...)`, which a strict
// Content-Security-Policy blocks unless script-src contains 'unsafe-eval'. The HTML validation worker
// receives its configuration from this application (never from message content), so schema
// validation of that configuration adds nothing here; the shim accepts it as is. The validation of
// the HTML message body itself does not use Ajv and works unchanged.
export default class Ajv {
    constructor() {
        this.cache = new Map();
    }
    addMetaSchema() { return this; }
    addKeyword() { return this; }
    getSchema() { return undefined; }
    compile() {
        const validate = () => true;
        validate.errors = null;
        return validate;
    }
}
export { Ajv };
