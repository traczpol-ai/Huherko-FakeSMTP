using Microsoft.Playwright;
using System.Threading.Tasks;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI.PageModel
{
    public class MessageView
    {
        private readonly IPage page;

        public MessageView(IPage page)
        {
            this.page = page;
        }

        public async Task<ILocator> GetViewTabAsync()
        { 
            // Fallback selector
            return page.Locator("div[class*='el-tabs__item']:text-is('View')");
        }

        public async Task<ILocator> GetHtmlSubTabAsync()
        {
            try
            {
                var htmlTab = page.Locator("div[class*='el-tabs__item']:has-text('HTML')");
                await htmlTab.WaitForAsync(new LocatorWaitForOptions { Timeout = 1000 });
                return htmlTab;
            }
            catch
            {
                return null;
            }
        }

        public async Task<ILocator> GetHtmlFrameAsync()
        {
            await page.WaitForSelectorAsync("iframe.htmlview", new PageWaitForSelectorOptions { Timeout = 10000 });
            return page.Locator("iframe.htmlview");
        }

        public async Task<ILocator> GetSanitizationWarningAsync()
        {
            try
            {
                var warning = page.Locator("div[class*='el-alert--warning'] p:has-text('Message HTML was sanitized')");
                await warning.WaitForAsync(new LocatorWaitForOptions { Timeout = 1000 });
                return warning;
            }
            catch
            {
                return null;
            }
        }

        public async Task ClickViewTabAsync()
        {
            var viewTab = await GetViewTabAsync();
            await viewTab.ClickAsync();
        }

        public async Task ClickHtmlSubTabAsync()
        {
            var htmlSubTab = await GetHtmlSubTabAsync();
            if (htmlSubTab != null)
            {
                await htmlSubTab.ClickAsync();
            }
        }

        public async Task ClickHtmlTabAsync()
        {
            // First click on the View tab, then on HTML sub-tab if it exists
            await ClickViewTabAsync();
            await page.WaitForTimeoutAsync(500); // Wait for content to load
            await ClickHtmlSubTabAsync();
        }

        /// <summary>The frame with the message: it is inside the host page preview-frame.html (iframe.htmlview), which has its own CSP.</summary>
        public static IFrameLocator MessageFrame(IPage page) => page.FrameLocator("iframe.htmlview").FrameLocator("#message");

        /// <summary>The iframe element of the message (sandbox without scripts and without the origin of the application).</summary>
        public static ILocator MessageFrameElement(IPage page) => page.FrameLocator("iframe.htmlview").Locator("#message");

        public async Task<string> GetHtmlFrameContentAsync()
        {
            await GetHtmlFrameAsync();
            return await MessageFrame(page).Locator("body").InnerHTMLAsync();
        }

        public async Task<bool> IsSanitizationWarningVisibleAsync()
        {
            var warning = await GetSanitizationWarningAsync();
            return warning != null && await warning.IsVisibleAsync();
        }

        public async Task WaitForHtmlFrameAsync()
        {
            await page.WaitForSelectorAsync("iframe.htmlview", new PageWaitForSelectorOptions { Timeout = 10000 });
            var frame = page.Locator("iframe.htmlview");
            await frame.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 10000 });
        }
    }
}