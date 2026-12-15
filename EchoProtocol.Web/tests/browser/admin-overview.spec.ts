import { expect, test, type APIRequestContext } from "@playwright/test";

const backend = "http://127.0.0.1:3422";
const dashboard = "/api/admin/dashboard";
const activity = "/api/admin/game-activity";
const quality = activity + "/quality";
const matches = activity + "/matches";
const finance = "/api/admin/finance";
const operations = { observedAtUtc: "2026-12-09T00:00:00Z", onlinePlayersEstimate: 3, activeRooms: 2,
  activeMatches: 1, registeredPlayers: 26, recentRooms: [],
  activity: { fromUtc: "2026-11-09T17:00:00Z", players: 13, started: 308, withResult: 51, missingResult: 103, inProgress: 3, expired: 150, unclassified: 1 } };
const daily = [2, 4, 6, 8, 3, 0, 1, 5, 8, 10, 7, 4, 3, 5, 4, 8, 6, 12, 9, 7, 4, 6, 10, 8, 6, 8, 11, 13, 8, 3]
  .map((players, i) => ({ date: new Date(Date.UTC(2026, 10, 10 + i)).toISOString().slice(0, 10), players }));
const engagement = { coverageFrom: "2026-10-01", today: "2026-12-09", todayPlayers: 3, daily,
  sevenDayPlayers: 15, thirtyDayPlayers: 19, players: { registrations: 5, returningPlayers: 12, levels: [] },
  retention: [], funnel: null };
const build = { version: "1.0", buildId: "00000000-0000-0000-0000-000000000001", players: 3, windows: 1,
  hostFrames: 60, hostMilliseconds: 1000, clientFrames: 80, clientMilliseconds: 2000,
  pingSamples: 2, pingMilliseconds: 60, pingP95: { milliseconds: 36, samples: 2 },
  joinAttempts: 5, joinFailures: 1, createFailures: 0, matchInterruptions: 0, reconnectFailures: 0 };
const performanceReport = { from: "2026-11-10", versions: ["1.0"], players: 4,
  pingP95: { milliseconds: 70, samples: 8 }, builds: [build, { ...build, buildId: "00000000-0000-0000-0000-000000000002",
    hostFrames: 120, hostMilliseconds: 3000, clientFrames: 120, pingSamples: 6, pingMilliseconds: 340,
    pingP95: { milliseconds: 70, samples: 6 }, joinFailures: 0 }] };

async function setup(request: APIRequestContext, overrides = {}) {
  await request.post(backend + "/__operations", { data: { reports: {
    [dashboard]: operations, [activity]: engagement, [quality]: performanceReport, ...overrides,
  } } });
}

test.beforeEach(async ({ context, request, baseURL }) => {
  await setup(request);
  const payload = Buffer.from(JSON.stringify({ sub: "commerce-admin-fixture", unique_name: "ADMIN",
    role: "ADMIN", exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: baseURL! }]);
});

test.afterEach(async ({ request }) => {
  await request.post(backend + "/__audit-read", { data: {} });
  await request.post(backend + "/__operations");
});

test("overview viewport matrix", async ({ page }) => {
  await page.goto("/admin?days=30");
  await expect(page.getByText("Field Scanner · Đồng hạng theo lượt mua", { exact: true })).toBeVisible();
  await expect(page.getByText("308", { exact: true })).toBeVisible();
  for (const [width, height] of [[1920, 1080], [1440, 900], [1280, 800], [768, 1024], [390, 844]]) {
    await page.setViewportSize({ width, height });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
    if (process.env.ECHO_OVERVIEW_SHOTS)
      await page.screenshot({ path: process.env.ECHO_OVERVIEW_SHOTS + "-" + width + ".png", fullPage: true });
  }
});

test("raw operations, official results and quality use their own samples", async ({ page }) => {
  await page.goto("/admin");
  const distribution = page.getByRole("figure", { name: "Trạng thái ghi nhận kết quả" });
  for (const value of ["51 (16,6%)", "103 (33,4%)", "3 (1,0%)", "150 (48,7%)", "1 (0,3%)"]) await expect(distribution).toContainText(value);
  for (const value of ["2/3 · 66,7%", "1/4 · 25,0%", "2/5 · 40,0%", "1/10 · 10,0%", "2/8 · 25,0%",
    "45 FPS / 50 FPS", "50 ms", "70 ms · 8 mẫu"]) await expect(page.getByText(value, { exact: true })).toBeVisible();
  for (const [name, key, value] of [[/Trận đã bắt đầu/, "tab", "matches"], [/Trận có kết quả/, "outcomes", "WIN,LOSE"],
    [/Trận cần xem/, "missingResultOnly", "true"], [/Đang chơi/, "operationState", "inProgress"],
    [/Hết hạn, chưa có kết quả/, "operationState", "expired"], [/Chưa rõ trạng thái/, "operationState", "unclassified"]] as const) {
    const link = await page.getByRole("link", { name }).getAttribute("href");
    const url = new URL(link!, page.url());
    expect(url.pathname).toBe("/admin/matches");
    expect(Object.fromEntries(url.searchParams)).toMatchObject({ reportScope: "operations",
      observedAtUtc: operations.observedAtUtc, startedFrom: "2026-11-10", startedTo: "2026-12-09", [key]: value });
  }
  await page.getByRole("link", { name: "Xem báo cáo chất lượng chơi" }).click();
  await expect(page.getByText("50 FPS", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("50 ms", { exact: true }).first()).toBeVisible();
  await page.goBack();
  await page.getByRole("link", { name: "Lượt rời trận đã xác nhận" }).click();
  await expect(page).toHaveURL(/matches\?days=30#departures$/);
  await expect(page.getByText(/2 \/ 5 lượt có kết quả/)).toBeVisible();
});

test("zero, unavailable, inconsistent and expired snapshots", async ({ request, page }) => {
  const empty = { players: 0, started: 0, missingResult: 0, withResult: 0, inProgress: 0, expired: 0, unclassified: 0, fromUtc: "2026-12-08T17:00:00Z" };
  await setup(request, { [dashboard]: { ...operations, activity: empty }, [quality]: { builds: [] },
    [matches]: { results: [], activity: { maps: [], players: 0, secondMatchPlayers: 0 } } });
  await page.goto("/admin?days=1");
  await expect(page.getByText("Chưa có trận trong kỳ")).toBeVisible();
  await expect(page.getByRole("link", { name: /Trận có kết quả/ })).toContainText("—");
  await expect(page.getByText("Không có đơn chờ cộng Credits")).toBeVisible();
  await expect(page.getByText("Chưa có mẫu đo trong kỳ.")).toBeVisible();
  await expect(page.getByText("Thắng / kết quả trong kỳ").locator("..")).toContainText("—");
  for (const patch of [{ started: null }, { withResult: 1 }, { missingResult: -1 }, { players: null }, { inProgress: 1 }, { expired: -1 }, { unclassified: null }]) {
    await setup(request, { [dashboard]: { ...operations, activity: { ...empty, ...patch } } });
    await page.reload();
    await expect(page.getByText(/thiếu hoặc không nhất quán/)).toBeVisible();
    await expect(page.getByRole("figure", { name: "Trạng thái ghi nhận kết quả" })).toHaveCount(0);
    await expect(page.getByText("Thiếu số liệu trận")).toBeVisible();
  }
  await request.post(backend + "/__operations", { data: { inProgress: true, expiredRoom: true } });
  await page.reload();
  for (const name of [/Phòng đang mở/, /Trận đang diễn ra/]) await expect(page.getByRole("link", { name })).toContainText("0");
});

test("partial coverage, keyboard, map groups and pending reconnect", async ({ page, request }) => {
  await setup(request, {
    [activity]: { ...engagement, coverageFrom: daily[1].date, daily: [{ ...daily[0], players: null }, ...daily.slice(1)],
      players: { returningPlayers: null, registrations: 1, levels: [] } },
    [matches]: { results: [], activity: { maps: [{ mapId: null, started: 1 }, { mapId: "Salvage_SciFi", started: 2 }] },
      timings: [{ kind: "Reconnect", succeeded: 1, cancelled: 2, failed: 0, pending: 3 }],
      departuresByMap: [{ voluntary: 4, afterFailedReconnect: 4, unclear: 3 }],
      departureRate: { confirmedDepartures: 1, classifiedParticipations: 3, confirmedPlayers: 1 } },
  });
  await page.goto("/admin");
  await expect(page.getByText(/Người chơi cũ quay lại/).locator("..")).toContainText("—");
  await expect(page.locator("main li.chart-point")).toHaveText([/Thu hồi.*2/, /chưa xác định.*1/]);
  await expect(page.getByText(/1 thành công · 0 lỗi · 2 hủy · 3 chờ/)).toBeVisible();
  await expect(page.getByText("1/3 · 33,3%")).toBeVisible();
  const first = page.getByRole("img", { name: /10\/11\/2026 · Thiếu dữ liệu/ });
  await first.focus();
  await expect(first.locator(".chart-tip")).toBeVisible();
  await expect(first.locator(".daily-bar")).toHaveCSS("height", "0px");
  await page.keyboard.press("ArrowRight");
  await expect(page.getByRole("img", { name: /11\/11\/2026 · 4 người/ })).toBeFocused();
  await page.keyboard.press("ArrowLeft");
  await expect(first).toBeFocused();
  await page.keyboard.press("Shift+Tab");
  const summary = page.getByRole("group", { name: "Người mở game theo ngày", exact: true })
    .getByRole("button", { name: "Bảng số liệu" });
  await expect(summary).toBeFocused();
  await expect(summary).toHaveCSS("outline-style", "solid");
  await page.keyboard.press("Enter");
  const table = page.getByRole("table", { name: "Người mở game theo ngày" });
  await expect(table.getByRole("row", { name: /10\/11\/2026 —/ })).toBeVisible();
  await expect(table.getByRole("row", { name: /15\/11\/2026 0/ })).toBeVisible();
});

test("currencies, order dates, awaiting Credits and item ranking stay separate", async ({ page, request }) => {
  await setup(request, { [finance]: { fromUtc: operations.activity.fromUtc, toUtc: operations.observedAtUtc,
    paidTotals: [{ currency: "USD", amount: 10, orders: 1 }, { currency: "VND", amount: 60000, orders: 3 }],
    awaitingCreditsCount: 2, creditsAdded: 1500, creditsSpent: 11625, purchaseCount: 15,
    topItems: [{ name: "Scanner", purchases: 5, creditsSpent: 5000 }, { name: "Kit", purchases: 5, creditsSpent: 3500 }] } });
  await page.goto("/admin");
  const money = page.getByRole("region", { name: "Nạp tiền và mua vật phẩm" });
  await expect(money).toContainText(/10,00\s*(US\$|\$|USD) · 60\.000\s*₫/);
  await expect(money).toContainText("11.625 Credits");
  await expect(money).toContainText("Scanner · Đồng hạng theo lượt mua");
  await expect(money.getByText("Lượt nạp đã xác nhận").locator("..")).toContainText("4");
  const waiting = page.getByRole("link", { name: /2 đơn đã thanh toán/ });
  const url = new URL((await waiting.getAttribute("href"))!, page.url());
  expect(Object.fromEntries(url.searchParams)).toEqual({ fromUtc: operations.activity.fromUtc,
    toUtc: operations.observedAtUtc, dateBy: "paid", status: "PAID" });
});

test("URL validation, midnight UTC+7, refresh and browser history", async ({ page, request }) => {
  await setup(request, { [dashboard]: { ...operations, observedAtUtc: "2026-12-08T17:00:00Z",
    activity: { ...operations.activity, fromUtc: "2026-12-08T17:00:00Z" } } });
  await page.goto("/admin?days=7e0&map=invalid&version=bad%21&difficulty=bad&build=bad");
  const period = page.getByRole("combobox", { name: "Khoảng thời gian" });
  await expect(period).toHaveValue("30");
  const matchReport = page.getByRole("link", { name: "Xem báo cáo trận chính thức" });
  const qualityReport = page.getByRole("link", { name: "Xem báo cáo chất lượng chơi" });
  await expect(matchReport).toHaveAttribute("href", "/admin/activity/matches?days=30");
  await expect(qualityReport).toHaveAttribute("href", "/admin/activity/quality?days=30");
  await page.goto("/admin?days=1&map=SciFi&difficulty=HARD&version=1.0&build=" + build.buildId);
  await expect(page.getByRole("link", { name: /Trận đã bắt đầu/ })).toHaveAttribute("href",
    /startedFrom=2026-12-09&startedTo=2026-12-09/);
  await period.selectOption("7");
  await expect(matchReport).toHaveAttribute("href", "/admin/activity/matches?days=7&map=SciFi&difficulty=HARD");
  const filtered = "/admin/activity/quality?days=7&version=1.0&build=" + build.buildId;
  await expect(qualityReport).toHaveAttribute("href", filtered);
  await setup(request, { [dashboard]: { ...operations, activeRooms: 9 } });
  await page.getByRole("button", { name: "Làm mới" }).click();
  await expect(page.getByRole("link", { name: /Phòng đang mở/ })).toContainText("9");
  await expect(qualityReport).toHaveAttribute("href", filtered);
  await page.goBack();
  await expect(period).toHaveValue("1");
  await expect(matchReport).toHaveAttribute("href", /days=1&map=SciFi&difficulty=HARD/);
});

test("a failed secondary source retries locally, forbidden data uses the admin boundary", async ({ page, request }) => {
  const failure = backend + "/__audit-read";
  await request.post(failure, { data: { path: quality, status: 503 } });
  await page.goto("/admin");
  await expect(page.getByText("Chưa tải được dữ liệu")).toBeVisible();
  await expect(page.getByText("Field Scanner · Đồng hạng theo lượt mua", { exact: true })).toBeVisible();
  await expect(page.getByText("2/8 · 25,0%")).toBeVisible();
  await request.post(failure, { data: {} });
  await page.getByRole("button", { name: "Thử lại" }).click();
  await expect(page.getByText("45 FPS / 50 FPS")).toBeVisible();
  await request.post(failure, { data: { path: dashboard, status: 403 } });
  await page.reload();
  await expect(page.getByRole("heading", { name: "Không tải được trang" })).toBeVisible();
  await expect(page.getByText("308", { exact: true })).toHaveCount(0);
  await expect(page.getByText("Internal fixture diagnostic")).toHaveCount(0);
});

test("anonymous and player sessions cannot open the admin overview", async ({ page, context, baseURL }) => {
  await context.clearCookies();
  await page.goto("/admin");
  await expect(page).toHaveURL(/\/login/);
  const payload = Buffer.from(JSON.stringify({ sub: "commerce-fixture", unique_name: "PLAYER",
    role: "PLAYER", exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: baseURL! }]);
  await page.goto("/admin");
  await expect(page).toHaveURL(/\/dashboard$/);
  await expect(page.getByText("308", { exact: true })).toHaveCount(0);
});

test("90 days on mobile, zero samples, and no private payload in the overview", async ({ page, request }) => {
  const series = Array.from({ length: 90 }, (_, i) => ({
    date: new Date(Date.UTC(2026, 11, 9 - 89 + i)).toISOString().slice(0, 10), players: i % 4,
  }));
  await setup(request, {
    [activity]: { ...engagement, coverageFrom: series[0].date, daily: series, players: { returningPlayers: null } },
    [dashboard]: { ...operations, recentRooms: [{ hostUsername: "private-host-fixture", roomInstanceId: "private-room" }] },
    [quality]: { ...performanceReport, pingP95: null, builds: [{ ...build, joinAttempts: 0, joinFailures: 0,
      hostMilliseconds: 0, clientMilliseconds: 0, pingSamples: 0 }] },
  });
  await page.setViewportSize({ width: 390, height: 844 });
  const response = await page.goto("/admin?days=90");
  expect(await response!.text()).not.toContain("private-host-fixture");
  await expect(page.getByText("Vào phòng thất bại").locator("..")).toContainText("—");
  await expect(page.getByText("Ping P95").locator("..")).toContainText("—");
  await expect(page.locator(".daily-column")).toHaveCount(90);
  await page.getByRole("group", { name: "Người mở game theo ngày", exact: true })
    .getByRole("button", { name: "Bảng số liệu" }).click();
  await expect(page.getByRole("table").getByRole("row")).toHaveCount(91);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  await page.getByText("Menu quản trị", { exact: false }).first().click();
  await expect(page.getByRole("link", { name: "Nạp và chi", exact: true })).toHaveAttribute("href", "/admin/finance?days=90");
});

test("admin menu and report tabs share the overview theme at desktop and mobile widths", async ({ page }) => {
  test.setTimeout(90000);
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/admin");
  const menu = page.getByRole("navigation", { name: "Điều hướng quản trị", exact: true });
  const paths = await menu.getByRole("link").evaluateAll(links => links.map(link => link.getAttribute("href")!));
  expect(paths).toHaveLength(15);
  expect(paths).toContain("/admin/payment-packages");
  const shell = page.locator(".admin-shell");
  const background = await shell.evaluate(node => getComputedStyle(node).backgroundColor);
  for (const path of [...paths, "/admin/activity/matches", "/admin/activity/quality", "/admin/matches?tab=matches",
    "/admin/shop-promotions", "/admin/wallet-transactions", "/admin/purchases", "/admin/economy?tab=analytics"]) {
    await page.goto(path);
    await expect(page.locator("main h1"), path).toBeVisible();
    await expect(page.locator("main h1"), path).not.toHaveText("Không tải được trang");
    await expect(shell, path).toHaveCSS("background-color", background);
    await expect(menu.locator('[aria-current="page"]'), path).toHaveCount(1);
    await expect(page.locator("main")).not.toContainText("Đang tải");
    for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 900 });
      await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth), { message: path })
        .toBeLessThanOrEqual(width);
      if (["/admin/payments", "/admin/wallet-transactions", "/admin/purchases"].includes(path)) {
        const last = page.locator(".transaction-table th:visible").last();
        expect(await last.evaluate(th => th.closest("table")!.getBoundingClientRect().right - th.getBoundingClientRect().right), path)
          .toBeLessThan(2);
      }
      if (process.env.ECHO_ADMIN_TABS)
        await page.screenshot({ path: process.env.ECHO_ADMIN_TABS + "/" + path.replace(/[^a-z-]/g, "_") + "-" + width + ".png" });
    }
    await page.setViewportSize({ width: 1440, height: 900 });
  }
});

test("player charts keep retention samples and the selected metric when switching views", async ({ page, request }) => {
  await setup(request, { [activity]: {
    ...engagement, players: { ...engagement.players, levels: [{ level: 1, players: 7 }, { level: 2, players: 2 }] },
    funnel: { from: "2026-11-10", registered: 12, openedGame: 10, enteredMatch: 8, hasMatchResult: 6, hasRewardReceipt: 5 },
    retention: [
      { day: 1, eligible: 10, returned: 3, returnedOnOrAfter: 8 },
      { day: 7, eligible: 4, returned: 0, returnedOnOrAfter: 2 },
      { day: 30, eligible: 0, returned: 0, returnedOnOrAfter: 0 },
    ],
  } });
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/admin/activity?days=30");
  await page.getByText("Số người theo cấp hiện tại", { exact: true }).click();
  const group = (name: string) => page.getByRole("group", { name, exact: true });
  const retention = group("Người chơi mới quay lại");
  await expect(retention.locator("strong")).toHaveText(["30%", "0%", "—"]);
  await retention.getByRole("combobox").selectOption({ label: "Tỷ lệ từ ngày đó" });
  await expect(retention.locator("strong")).toHaveText(["80%", "50%", "—"]);
  for (const name of ["Người chơi mới quay lại", "Người mở game theo ngày", "Số người theo cấp hiện tại", "Hành trình người chơi mới"]) {
    const section = group(name);
    await section.getByRole("button", { name: "Bảng số liệu" }).click();
    await expect(section.getByRole("table")).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
    await section.getByRole("button", { name: "Biểu đồ" }).click();
    await expect(section.getByRole("button", { name: "Biểu đồ" })).toHaveAttribute("aria-pressed", "true");
  }
  await expect(retention.locator("strong")).toHaveText(["80%", "50%", "—"]);
});

test("quality drilldown keeps its build across periods and releases it on version change", async ({ page, request }) => {
  await setup(request, { [quality]: { ...performanceReport, versions: ["1.0", "2.0"] } });
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/admin/activity/quality");
  const builds = page.getByRole("group", { name: "Chất lượng theo bản game", exact: true });
  await expect(builds.locator("figure strong")).toHaveText(["40 FPS", "60 FPS"]);
  await builds.getByRole("combobox").selectOption({ label: "Ping P95" });
  await expect(builds.locator("figure strong")).toHaveText(["36 ms", "70 ms"]);
  await builds.getByRole("button", { name: "Bảng số liệu" }).click();
  await expect(builds.getByRole("table")).toContainText("P95 70 ms");
  await builds.getByRole("button", { name: "Biểu đồ" }).click();
  await expect(page.getByRole("link", { name: "Bản 00000000…0002" })).toBeVisible();
  await page.getByRole("link", { name: "Bản 00000000…0001" }).click();
  const apply = page.getByRole("button", { name: "Áp dụng", exact: true });
  const query = async () => (await (await request.get(backend + "/__operations")).json()).data.qualityQuery;
  await expect(page.getByText("Bản " + build.buildId, { exact: true })).toBeVisible();
  for (const days of ["30", "7"]) {
    await page.getByLabel("Thời gian", { exact: true }).selectOption(days);
    await apply.click();
    await expect(page).toHaveURL(new RegExp("days=" + days + "&version=1.0&build=" + build.buildId));
    await expect.poll(query).toEqual({ days, version: "1.0", build: build.buildId });
  }
  await page.getByLabel("Phiên bản", { exact: true }).selectOption("2.0");
  await apply.click();
  await expect.poll(query).toEqual({ days: "7", version: "2.0" });
  await expect(page).not.toHaveURL(/build=/);
  await page.goBack();
  await expect(page.getByText("Bản " + build.buildId, { exact: true })).toBeVisible();
  await page.getByLabel("Phiên bản", { exact: true }).selectOption("");
  await apply.click();
  await expect.poll(query).toEqual({ days: "7" });
});

test("overview, finance and purchase records use the same purchases", async ({ page }) => {
  for (const path of ["/admin", "/admin/finance"]) {
    await page.goto(path + "?days=30");
    await expect(page.getByText("Giao dịch mua thành công").locator("..")).toContainText("3");
  }
  await page.goto("/admin/purchases?userId=14000000-0000-0000-0000-000000000003&fromUtc=2026-11-09T17:00:00Z&toUtc=2026-12-09T00:00:00Z");
  const table = page.getByRole("table");
  for (const name of ["Field Scanner", "Limited Coat", "Noise Maker"])
    await expect(table.getByRole("link", { name })).toBeVisible();
  await page.goto("/admin/purchases?fromUtc=2026-12-08T17:00:00Z");
  await expect(table.getByText("Không có lượt mua phù hợp")).toBeVisible();
});

test("balance scope, alert window, partial data and admin logout", async ({ page, request, context }) => {
  await page.goto("/admin/balance-analytics?days=1&testOnly=true");
  await expect(page.getByText("Ngoài tập chính thức", { exact: true }).filter({ visible: true })).toBeVisible();
  await expect(page.locator("main")).toContainText("08/12/2026 00:01 đến 09/12/2026 00:01");
  await setup(request, { [dashboard]: { ...operations,
    activity: { ...operations.activity, fromUtc: "2026-12-08T17:00:00Z" } } });
  await page.goto("/admin?days=1");
  await expect(page.locator(".overview-alerts h2")).toContainText("Cần kiểm tra trong kỳ");
  await expect(page.locator(".overview-alerts h2")).toContainText("09/12/2026");
  await expect(page.getByText("Không có đơn chờ cộng Credits")).toBeVisible();
  await request.post(backend + "/__audit-read", { data: { path: dashboard, status: 503 } });
  await page.goto("/admin?days=90");
  await expect(page.locator(".overview-alerts")).toContainText("90 ngày gần nhất");
  await expect(page.locator(".overview-alerts")).toContainText("Thiếu số liệu trận");
  const response = await context.request.post("/api/auth/logout", { headers: { Origin: new URL(page.url()).origin }, maxRedirects: 0 });
  expect(response.status()).toBe(303);
  expect(response.headers().location).toBe("/login");
  expect((await context.cookies()).some(cookie => cookie.name === "echo_session")).toBe(false);
  expect((await (await request.get(backend + "/__operations")).json()).data.writes).toContainEqual({ path: "/api/auth/logout-current" });
});

test("create a game listing, edit its title and stop sales", async ({ page }) => {
  await page.goto("/admin/economy?tab=items");
  const confirm = page.getByRole("button", { name: "Xác nhận", exact: true });
  await page.getByRole("button", { name: "Thêm vật phẩm", exact: true }).click();
  await page.getByLabel("Mở bán ngay").check();
  await page.getByLabel("Lý do thay đổi").fill("Mở bán theo kế hoạch");
  await page.getByRole("button", { name: "Lưu vật phẩm" }).click();
  await confirm.click();
  const row = page.getByRole("row").filter({ hasText: "Jammo" }).first();
  await row.getByRole("button", { name: "Thông tin" }).click();
  await page.getByLabel("Tên vật phẩm", { exact: true }).fill("Jammo II");
  await page.getByLabel("Lý do thay đổi").fill("Cập nhật tên hiển thị");
  await page.getByRole("button", { name: "Lưu vật phẩm" }).click();
  await confirm.click();
  await expect(row).toContainText("Jammo II");
  await row.getByRole("button", { name: "Chỉnh sửa" }).click();
  await page.getByLabel("Lý do thay đổi").fill("Kết thúc đợt bán thử");
  await page.getByText("Trạng thái và lịch bán").click();
  await page.getByRole("button", { name: "Ngừng bán" }).click();
  await confirm.click();
  await expect(row).toContainText("Ngừng bán");
});

test("logout reports local-only cleanup if revocation is unavailable", async ({ page, request, context, baseURL }) => {
  await request.post(backend + "/__audit-read", { data: { path: "/api/auth/logout-current", status: 503 } });
  const response = await context.request.post("/api/auth/logout", { headers: { Origin: baseURL! }, maxRedirects: 0 });
  expect(response.headers().location).toBe("/login?logout=local");
  expect((await context.cookies()).some(cookie => cookie.name === "echo_session")).toBe(false);
  await page.goto("/login?logout=local");
  await expect(page.locator("main").getByRole("alert")).toContainText("Máy chủ chưa xác nhận thu hồi phiên.");
});
