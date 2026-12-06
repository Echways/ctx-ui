using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace CtxUi.IntegrationTests;

public class PanelNavigationTests
{
    [Fact]
    public async Task A_long_extension_tab_keeps_one_active_marker_and_all_dots_on_the_rail()
    {
        const string title = "Настройки расширения с длинным названием в боковой панели";
        await using var gateway = await SampleExtensionHost.StartAsync(new Dictionary<string, string>
        {
            ["CtxUi:Extensions:sample:Title"] = title
        });
        await using var session = await PanelSession.SignInAsync(gateway);
        var page = session.Page;
        await page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.Reduce });
        var nav = page.GetByRole(AriaRole.Navigation);
        var extension = nav.GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = title, Exact = true });

        await Expect(nav.Locator(".mark.placed")).ToHaveCountAsync(1);
        Assert.True(await nav.EvaluateAsync<bool>("""
            nav => {
                const rail = document.querySelector('.main').getBoundingClientRect().left;
                return [...nav.querySelectorAll('a')].every(link => Math.abs(link.getBoundingClientRect().right - rail) < 1);
            }
            """));

        await extension.ClickAsync();
        await Expect(extension).ToHaveAttributeAsync("aria-current", "page");
        await Expect(page.GetByTestId("sample-note")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("""
            () => {
                const mark = document.querySelector('.nav .mark.placed')?.getBoundingClientRect();
                const link = document.querySelector('.nav a.active')?.getBoundingClientRect();
                return mark && link && Math.abs(mark.y + mark.height / 2 - link.y - link.height / 2) < 1;
            }
            """);
        Assert.Equal("none", await page.Locator(".main .head").EvaluateAsync<string>(
            "head => getComputedStyle(head, '::before').content"));
    }
}
