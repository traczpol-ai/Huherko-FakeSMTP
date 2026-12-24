// Starts Swagger UI on /api/index.html (ApiDocumentationPage.cs). A file, because the Content-Security-Policy allows no inline scripts.
window.addEventListener("load", function () {
    window.ui = window.SwaggerUIBundle({
        url: "./v1/swagger.json",
        validatorUrl: null,
        docExpansion: "none",
        dom_id: "#swagger-ui",
        deepLinking: true,
        presets: [window.SwaggerUIBundle.presets.apis],
        plugins: [window.SwaggerUIBundle.plugins.DownloadUrl],
        layout: "BaseLayout" // without the top bar: there is one document to choose, and the logo there has an inline style
    });
});
