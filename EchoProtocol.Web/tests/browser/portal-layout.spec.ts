import { expect, test, type BrowserContext, type Locator, type Page } from "@playwright/test";

const fixture = "http://127.0.0.1:3422";
const viewportSizes = [
  { width: 390, height: 844 }, { width: 768, height: 1024 },
  { width: 1366, height: 768 }, { width: 1920, height: 1080 },
];

async function session(context: BrowserContext, sub: string, role: "PLAYER" | "ADMIN", lifetime = 3600) {
  const payload = Buffer.from(JSON.stringify({ sub, role, unique_name: role,
    exp: Math.floor(Date.now() / 1000) + lifetime })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: "http://127.0.0.1:3421" }]);
}

async function noPageOverflow(page: Page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);
}

test("long account names stay readable and tabs remain reachable", async ({ page, context, request }) => {
  await session(context, "commerce-admin-fixture", "ADMIN");
  for (const username of ["a", "b".repeat(89), "c".repeat(100), "d".repeat(64) + "@example.invalid"]) {
    await request.post(fixture + "/__operations", { data: { username } });
    await page.goto("/admin/users/14000000-0000-0000-0000-000000000003");
    await expect(page.getByText(username, { exact: true }).first()).toBeVisible();
    for (const size of viewportSizes) {
      await page.setViewportSize(size);
      await noPageOverflow(page);
    }
    await page.setViewportSize(viewportSizes[0]);
    const tabs = page.getByRole("navigation", { name: "Mục tài khoản" });
    await tabs.getByRole("link", { name: "Kho đồ" }).click();
    await expect(page).toHaveURL(/tab=inventory/);
    await noPageOverflow(page);
  }
  await request.post(fixture + "/__operations");
});

test("map tables accept arrow keys only when scrollable and allow Tab to leave", async ({ page, context, request }) => {
  await request.post(fixture + "/__commerce");
  await session(context, "commerce-admin-fixture", "ADMIN");
  await page.setViewportSize(viewportSizes[0]);
  await page.goto("/admin/activity/matches");
  await expect(page.getByRole("group", { name: "Chơi lại theo bản đồ", exact: true })).toBeVisible();
  await page.locator("main details").evaluateAll(items => items.forEach(item => item.setAttribute("open", "")));
  for (const button of await page.getByRole("button", { name: "Bảng số liệu", exact: true }).all()) await button.click();
  await expect(page.getByRole("table", { name: "Chơi lại theo bản đồ" })).toBeVisible();
  const tables = page.locator("main table:visible").locator("..");
  await expect.poll(() => tables.count()).toBeGreaterThanOrEqual(9);
  for (const size of viewportSizes) {
    await page.setViewportSize(size);
    await noPageOverflow(page);
    for (const table of await tables.all()) {
      const [horizontal, vertical] = await table.evaluate(el =>
        [el.scrollWidth > el.clientWidth + 1, el.scrollHeight > el.clientHeight + 1]);
      if (!horizontal && !vertical) {
        await expect(table).not.toHaveAttribute("tabindex", "0");
        continue;
      }
      await expect(table).toHaveAttribute("tabindex", "0");
      await expect(table).toHaveAccessibleName(/.+/);
      if (size.width === 390) {
        await table.focus();
        await page.keyboard.press("Shift+Tab");
        await page.keyboard.press("Tab");
        await visibleFocus(table);
        await page.keyboard.press(horizontal ? "ArrowRight" : "ArrowDown");
        await expect.poll(() => table.evaluate((el, x) => x ? el.scrollLeft : el.scrollTop, horizontal)).toBeGreaterThan(0);
        await page.keyboard.press("Tab");
        await expect(table).not.toBeFocused();
      }
    }
  }
});

test("profile survives lost and expired sessions and ignores external destinations", async ({ page, context }) => {
  for (const state of ["missing", "expired", "external"]) {
    await context.clearCookies();
    if (state === "expired") await session(context, "portal-fixture", "PLAYER", -60);
    await page.goto(state === "external" ? "/login?next=https%3A%2F%2Fexample.invalid" : "/profile");
    if (state !== "external") {
      await expect(page).toHaveURL(state === "missing" ? "/login?next=%2Fprofile" : "/login?expired=1&next=%2Fprofile");
    }
    await page.getByLabel("Tên đăng nhập").fill("portal-player");
    await page.getByLabel("Mật khẩu", { exact: true }).fill("fixture-only");
    await page.getByRole("button", { name: "Đăng nhập", exact: true }).click();
    await expect(page).toHaveURL(state === "external" ? "/dashboard" : "/profile");
  }
});

test("an uncertain purchase retries the confirmed request with the same key", async ({ page, context, request }) => {
  await request.post(fixture + "/__commerce");
  await session(context, "commerce-fixture", "PLAYER");
  const attempts: Record<string, unknown>[] = [];
  await page.route("**/api/bff/player/purchase", route => {
    attempts.push(route.request().postDataJSON());
    return attempts.length === 1
      ? route.fulfill({ status: 503, json: { success: false } })
      : route.continue();
  });
  await page.goto("/shop");
  await page.getByRole("button", { name: "Mua", exact: true }).first().click();
  await page.getByRole("button", { name: "Xác nhận mua", exact: true }).click();
  await page.getByRole("button", { name: "Thử lại", exact: true }).click();
  await expect(page.getByText("Đã sở hữu")).toBeVisible();
  expect(attempts).toHaveLength(2);
  expect(attempts[0].idempotencyKey).toBeTruthy();
  expect(attempts[1]).toEqual(attempts[0]);
});

test("inventory distinguishes free default from paid items", async ({ page, context, request }) => {
  await request.post(fixture + "/__commerce");
  await session(context, "commerce-fixture", "PLAYER");
  await page.goto("/inventory");
  await expect(page.getByText(/Chưa có vật phẩm bổ sung/)).toBeVisible();
  await expect(page.getByText(/Astronaut · Mặc định/)).toBeVisible();
  await page.getByRole("link", { name: "Đã mua", exact: true }).click();
  await expect(page.getByText("Bạn chưa mua vật phẩm nào.")).toBeVisible();
  await expect(page.getByText(/Astronaut · Mặc định/)).toHaveCount(0);
});

test.describe("Vietnam schedule on a device abroad", () => {
  test.use({ timezoneId: "America/Los_Angeles", viewport: { width: 390, height: 844 } });
  test("announcement fields and actions fit the mobile dialog", async ({ page, context, request }) => {
    await request.post(fixture + "/__commerce");
    await session(context, "commerce-admin-fixture", "ADMIN");
    await page.goto("/admin/announcements");
    await page.getByRole("button", { name: "Đăng thông báo", exact: true }).click();
    const dialog = page.getByRole("dialog", { name: "Đăng thông báo" });
    await expect(dialog.getByText(/Giờ Việt Nam .*UTC\+7/)).toHaveCount(0);
    for (const label of ["Tiếng Việt", "Tiếng Anh"]) {
      const group = dialog.getByRole("group", { name: label, exact: true });
      await expect(group.getByRole("textbox")).toHaveCount(2);
    }
    expect(await dialog.evaluate(el => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(1);
    const submit = dialog.locator('button[type="submit"]').last();
    await submit.scrollIntoViewIfNeeded();
    await expect(submit).toBeInViewport();
    await dialog.getByRole("button", { name: "Hủy", exact: true }).click();
    await expect(dialog).toBeHidden();
  });
});

async function visibleFocus(control: Locator) {
  await expect(control).toBeFocused();
  expect(await control.evaluate(element => {
    const style = getComputedStyle(element);
    return style.outlineStyle === "solid" && parseFloat(style.outlineWidth) >= 2;
  })).toBe(true);
}

test("configuration versions and read-only defaults reflow on every viewport", async ({ page, context, request }) => {
  await request.post(fixture + "/__configuration", { data: { balanceDefaults: true } });
  await session(context, "commerce-admin-fixture", "ADMIN");
  await page.setViewportSize(viewportSizes[0]);
  await page.goto("/admin/remote-fixed?tab=versions&mapId=SciFi");

  const records = page.getByRole("table", { name: "Phiên bản cấu hình" });
  const row = records.getByRole("row").filter({ has: page.getByRole("link", { name: "fixture-expedition" }) });
  await expect(row.getByRole("cell").filter({ hasText: "Đang kích hoạt" })).toBeVisible();
  expect(await row.evaluate(el => getComputedStyle(el).display)).toBe("grid");
  expect(await records.evaluate(el => el.parentElement!.scrollWidth - el.parentElement!.clientWidth)).toBeLessThanOrEqual(1);

  const showDefault = page.getByRole("navigation", { name: "Mục cấu hình trận" })
    .getByRole("link", { name: "Mặc định trong game", exact: true });
  await showDefault.focus();
  await visibleFocus(showDefault);
  await page.keyboard.press("Enter");
  const comparison = page.getByRole("table", { name: "Quái", exact: true });
  await expect(comparison).toBeVisible();
  await expect(comparison.getByRole("row").filter({ hasText: "Truy đuổi (m/s)" })).toContainText("9");
  await expect(page.getByRole("spinbutton")).toHaveCount(0);

  for (const size of viewportSizes) {
    await page.setViewportSize(size);
    await noPageOverflow(page);
    await expect(comparison).toBeVisible();
  }
  await expect(records).toHaveCount(0);
  await page.getByRole("combobox", { name: "Phiên bản game" }).selectOption("0.1.2");
  await page.getByRole("button", { name: "Xem mặc định" }).click();
  await expect(page.getByText("Chưa có thông số mặc định cho phạm vi này")).toBeVisible();
  await page.getByLabel("Bản đồ và chế độ").selectOption("Salvage_SciFi");
  await page.getByRole("button", { name: "Xem mặc định" }).click();
  const shop = page.getByRole("table", { name: "Cửa hàng của đội" });
  await expect(shop.getByText("Xe đẩy")).toBeVisible();
  await expect(page.getByRole("spinbutton")).toHaveCount(0);
  for (const size of viewportSizes) {
    await page.setViewportSize(size);
    await noPageOverflow(page);
    await expect(shop).toBeVisible();
  }
});

test("both portals provide skip navigation and visible focus after mobile menu moves", async ({ page, context, request }) => {
  await request.post(fixture + "/__configuration", { data: {} });
  await page.setViewportSize(viewportSizes[0]);
  const main = page.getByRole("main");
  for (const role of ["ADMIN", "PLAYER"] as const) {
    const admin = role === "ADMIN";
    await session(context, admin ? "commerce-admin-fixture" : "portal-fixture", role);
    await page.goto(admin ? "/admin/remote-fixed" : "/wallet/history");
    const skip = page.getByRole("link", { name: "Đến nội dung chính" });
    await expect(main.getByRole("heading", { level: 1 })).toHaveText(admin ? "Cấu hình trận" : "Lịch sử thanh toán");
    await expect.poll(() => page.evaluate(() => document.activeElement?.tagName)).toBe("BODY");
    await page.keyboard.press("Tab");
    await visibleFocus(skip);
    await skip.press("Enter");
    await expect(main).toBeFocused();

    const menu = page.locator(".admin-mobile-nav > summary");
    const nav = page.getByRole("navigation", { name: admin ? "Điều hướng quản trị di động" : "Điều hướng người chơi di động" });
    await menu.press("Enter");
    await expect(nav).toBeVisible();
    if (admin) {
      await expect(nav.getByRole("link", { name: "Giao dịch", exact: true })).toBeVisible();
      await expect(nav.locator("details")).toHaveCount(0);
    }
    await page.keyboard.press("Tab");
    await page.keyboard.press("Escape");
    await expect(nav).toBeHidden();
    await visibleFocus(menu);

    await menu.press("Enter");
    const destination = nav.getByRole("link", { name: admin ? "Từ cấm chat" : "Ví", exact: true });
    await destination.press("Enter");
    await expect(page).toHaveURL(admin ? "/admin/chat-words" : "/wallet");
    await expect(nav).toBeHidden();
    await expect(main).toBeFocused();

    const control = admin ? page.getByLabel("Thêm từ hoặc cụm từ") : page.getByRole("link", { name: "Lịch sử nạp" });
    await control.focus();
    await visibleFocus(control);
    await noPageOverflow(page);
  }
});

test("player history uses readable text and AA text contrast for each badge tone at every breakpoint", async ({ page, context, request }) => {
  await request.post(fixture + "/__portal", { data: { mode: "statuses" } });
  await session(context, "portal-fixture", "PLAYER");
  await page.setViewportSize(viewportSizes[0]);
  await page.goto("/wallet/history");
  const list = page.getByRole("list", { name: "Đơn thanh toán" });
  const expected = ["Đã thanh toán", "Chờ thanh toán", "Đã hoàn tất", "Thất bại", "Đã tạo", "Chưa rõ trạng thái"];
  for (const label of expected) await expect(list.getByText(label, { exact: true })).toBeVisible();
  await expect(list.getByText("NEW_VALUE", { exact: true })).toHaveCount(0);
  for (const size of viewportSizes) {
    await page.setViewportSize(size);
    await noPageOverflow(page);
    const minimum = await list.locator(".portal-status").evaluateAll(nodes => {
      const luminance = (cssColor: string) => {
        const linear = (cssColor.match(/[0-9.]+/g) ?? []).slice(0, 3).map(value => {
          const channel = Number(value) / 255;
          return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4;
        });
        return linear[0] * 0.2126 + linear[1] * 0.7152 + linear[2] * 0.0722;
      };
      return Math.min(...nodes.map(node => {
        const style = getComputedStyle(node);
        const colors = [luminance(style.color), luminance(style.backgroundColor)].sort((a, b) => b - a);
        return (colors[0] + 0.05) / (colors[1] + 0.05);
      }));
    });
    expect(minimum).toBeGreaterThanOrEqual(4.5);
  }
  await page.getByRole("link", { name: "Trang sau" }).click();
  await expect(page.getByRole("spinbutton", { name: "Chọn trang từ 1 đến 2" })).toHaveValue("2");
});
