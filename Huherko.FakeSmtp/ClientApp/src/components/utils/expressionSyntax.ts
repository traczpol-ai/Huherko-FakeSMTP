import { parseExpressionAt } from "acorn";

/**
 * Checks the syntax of a JavaScript expression and returns the error, or null when it is valid.
 * The expression is only parsed. `new Function(...)` cannot be used for this: the panel's Content-Security-Policy
 * has no 'unsafe-eval', so the browser refuses it and every expression would be reported as invalid.
 */
export function expressionSyntaxError(expression: string): string | null {
    if (!expression.trim()) {
        return "The expression is empty";
    }

    try {
        // The closing bracket on its own line also ends a trailing // comment and refuses text after the expression.
        const source = "(" + expression + "\n)";
        const node = parseExpressionAt(source, 0, { ecmaVersion: "latest", preserveParens: true });
        // "a) + (b" is valid only together with the added brackets.
        return node.type === "ParenthesizedExpression" && node.end === source.length ? null : "Unbalanced brackets";
    } catch (error: any) {
        return String(error?.message ?? error).replace(/\s*\(\d+:\d+\)$/, "");
    }
}
