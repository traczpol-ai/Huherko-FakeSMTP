using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Playwright;
using Huherko.FakeSmtp.Tests.E2E.WebUI.PageModel;
using Xunit;

namespace Huherko.FakeSmtp.Tests.E2E.WebUI
{
    [Collection("E2ETests")]
    public class E2ETests_WebUI_SearchMessages : E2ETestsWebUIBase
    {
        public E2ETests_WebUI_SearchMessages(ITestOutputHelper output) : base(output)
        {
        }

        [Fact]
        public void SearchResetsPagination()
        {
            RunUITestAsync(nameof(SearchResetsPagination), async (page, baseUrl, smtpPortNumber) =>
            {
                await page.GotoAsync(baseUrl.ToString());
                var homePage = new HomePage(page);
                var messageList = await WaitForAsync(async () => await homePage.GetMessageListAsync());

                string searchSubject = Guid.NewGuid().ToString();
                string otherSubject = Guid.NewGuid().ToString();
                // The newest message is first in the list, so with one row per page the other message is on page 2
                // and the message to search for is on page 1: it can be found only when the search goes back to page 1.
                await HomePage.SendTestEmailAsync(smtpPortNumber, otherSubject);
                await HomePage.SendTestEmailAsync(smtpPortNumber, searchSubject);

                var rows = page.Locator(".messagelist table.el-table__body tr");
                await rows.Filter(new() { HasText = searchSubject }).WaitForAsync();
                await rows.Filter(new() { HasText = otherSubject }).WaitForAsync();

                var pageSizeInput = page.Locator(".messagelist input[placeholder='Page size']");
                await pageSizeInput.FillAsync("1");
                await pageSizeInput.PressAsync("Enter");
                await page.Locator(".messagelist button.btn-next").ClickAsync();
                var otherMessageRow = page.Locator(".messagelist table.el-table__body tr").Filter(new() { HasText = otherSubject });
                await otherMessageRow.WaitForAsync();

                await page.Locator(".messagelist input[placeholder='Search']").FillAsync(searchSubject);
                var matchingRow = page.Locator(".messagelist table.el-table__body tr").Filter(new() { HasText = searchSubject });
                await matchingRow.WaitForAsync();
                var filteredOutRow = page.Locator(".messagelist table.el-table__body tr").Filter(new() { HasText = otherSubject });
                await filteredOutRow.WaitForAsync(new() { State = WaitForSelectorState.Detached });
                Assert.Equal(1, await matchingRow.CountAsync());
                Assert.Equal(0, await filteredOutRow.CountAsync());
            }, new UITestOptions
            {
                InMemoryDB = true
            });
        }

        /// <summary>Etap 7: panel Filters filtruje listę po polu Subject (zapytanie strukturalne do API).</summary>
        [Fact]
        public void FiltersPanelSearchesBySubject()
        {
            RunUITestAsync(nameof(FiltersPanelSearchesBySubject), async (page, baseUrl, smtpPortNumber) =>
            {
                await page.GotoAsync(baseUrl.ToString());
                var homePage = new HomePage(page);
                var messageList = await WaitForAsync(async () => await homePage.GetMessageListAsync());

                string searchSubject = "filter-" + Guid.NewGuid();
                string otherSubject = "other-" + Guid.NewGuid();
                await HomePage.SendTestEmailAsync(smtpPortNumber, searchSubject);
                await HomePage.SendTestEmailAsync(smtpPortNumber, otherSubject);

                var rows = page.Locator(".messagelist table.el-table__body tr");
                await rows.Filter(new() { HasText = otherSubject }).WaitForAsync();

                await page.Locator(".messagelist button.advancedsearchtoggle").ClickAsync();
                await page.Locator(".messagelist .advancedsearch input[name='subject']").FillAsync(searchSubject);

                await rows.Filter(new() { HasText = otherSubject }).WaitForAsync(new() { State = WaitForSelectorState.Detached });
                Assert.Equal(1, await rows.Filter(new() { HasText = searchSubject }).CountAsync());
                await page.Locator(".messagelist .el-badge sup").Filter(new() { HasText = "1" }).WaitForAsync();

                await page.Locator(".messagelist button.clearcriteria").ClickAsync();
                await rows.Filter(new() { HasText = otherSubject }).WaitForAsync();
            }, new UITestOptions
            {
                InMemoryDB = true
            });
        }
    }
}
