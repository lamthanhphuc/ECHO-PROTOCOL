import { expect, test, type BrowserContext, type Page } from "@playwright/test";

const fixture = "http://127.0.0.1:3422";

async function signIn(context: BrowserContext, sub: string, role: "ADMIN" | "PLAYER") {
  const payload = Buffer.from(JSON.stringify({ sub, role, unique_name: role,
    exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: "http://127.0.0.1:3421" }]);
}

async function openPage(page: Page, path: string, heading: string) {
  await page.goto(path);
  await expect(page.getByRole("heading", { name: heading, exact: true, level: 1 }), path).toBeVisible();
  const width = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(width, path).toBeLessThanOrEqual(1);
}

test("admin reporting, configuration and account screens render at the current viewport", async ({ page, context, request }) => {
  await request.post(fixture + "/__configuration", { data: { balanceDefaults: true } });
  await signIn(context, "commerce-admin-fixture", "ADMIN");
  for (const [path, heading] of [
    ["/admin/remote-fixed?create=1", "Tạo cấu hình trận"],
    ["/admin/remote-fixed/fixture-expedition", "fixture-expedition"],
    ["/admin/remote-fixed?mapId=Salvage_SciFi&version=fixture-draft", "Cấu hình trận"],
  ]) await openPage(page, path, heading);
  await openPage(page, "/admin/balance-analytics", "Báo cáo trận đấu");
  await expect(page.getByText("Trận có AI đánh giá", { exact: true })).toBeVisible();
  const groups = page.getByRole("group", { name: "So sánh kết quả theo nhóm" });
  await expect(groups.locator("figure strong")).toHaveText(["1", "1"]);
  await expect(page.getByText("Chưa đủ dữ liệu để so sánh hiệu quả giữa hai nhóm.")).toBeVisible();
  await groups.getByRole("button", { name: "Bảng số liệu" }).click();
  await expect(page.getByRole("row").filter({ hasText: "Giữ nguyên độ khó" })).toBeVisible();
  await expect(page.getByRole("cell", { name: "1 thắng / 1 trận (100%)" })).toBeVisible();
  await expect(page.getByText("Hoàn tác đã xác nhận", { exact: false })).toBeHidden();
  await expect(page.getByText("Chi tiết điều chỉnh", { exact: true })).toBeVisible();
  await page.getByText("Chi tiết điều chỉnh", { exact: true }).click();
  await expect(page.getByText("Chờ thời điểm phù hợp để đổi độ khó").locator("..")).toContainText("1 trận");
  await page.getByRole("group", { name: "Chi tiết điều chỉnh", exact: true }).getByRole("button", { name: "Bảng số liệu" }).click();
  await expect(page.getByRole("table", { name: "Chi tiết điều chỉnh" }).getByRole("row")).toHaveCount(5);
  await openPage(page, "/admin/ai-profile", "Cách tính hồ sơ AI");
  const projection = { scores: [{ dimension: "Survival", matchScore: 75, updatedScore: 63 }],
    countedNoise: 20, objectiveSpeed: null, historyMatches: 5, historyOpportunities: 20,
    historyMaxAgeDays: 30, historyHalfLifeDays: 7, thirtyDayHistoryWeight: .05 };
  await page.route("**/api/bff/admin/ai-profile/preview", route => route.fulfill({ json: {
    success: true, data: { before: projection, after: projection, previewFingerprint: "fixture-preview" },
  } }));
  const publish = page.getByRole("button", { name: "Áp dụng cho hồ sơ mới" });
  await expect(publish).toBeDisabled();
  await page.getByRole("button", { name: "Xem điểm trước và sau" }).click();
  await expect(page.getByRole("heading", { name: "Sau thay đổi" })).toBeVisible();
  await expect(publish).toBeEnabled();
  await page.getByLabel("Điểm hồ sơ trước trận").fill("65");
  await expect(publish).toBeDisabled();

  await request.post(fixture + "/__operations");
  for (const [path, heading] of [
    ["/admin", "Tổng quan vận hành"],
    ["/admin/matches", "Phòng và trận đấu"],
    ["/admin/users", "Người dùng"],
    ["/admin/announcements", "Thông báo trong game"],
    ["/admin/shop-promotions", "Sự kiện và ưu đãi"],
  ]) await openPage(page, path, heading);
});

test("match filters appear while the report is still loading", async ({ page, context, request }) => {
  await signIn(context, "commerce-admin-fixture", "ADMIN");
  await request.post(fixture + "/__audit-read", {
    data: { path: "/api/admin/game-activity/matches", delay: 2500, status: 503 },
  });
  try {
    await page.goto("/admin/activity?days=90");
    await page.getByRole("link", { name: "Bản đồ và trận đấu" }).click();
    await expect(page.getByText("Đang tải số liệu trận đấu…")).toBeVisible({ timeout: 1800 });
    await expect(page.getByRole("combobox", { name: "Khoảng thời gian" })).toHaveValue("90");
    await expect(page.getByText("Chưa tải được báo cáo trận đấu.")).toBeVisible();
    const retry = page.getByRole("link", { name: "Thử lại", exact: true });
    await expect(retry).toHaveAttribute("href", "/admin/activity/matches?days=90");
    await request.post(fixture + "/__audit-read", { data: {} });
    await retry.click();
    await page.getByRole("group", { name: "Lượt chơi và kết quả theo bản đồ" }).getByRole("button", { name: "Bảng số liệu" }).click();
    await expect(page.getByRole("table", { name: "Lượt chơi và kết quả theo bản đồ" })).toBeVisible();
  } finally {
    await request.post(fixture + "/__audit-read", { data: {} });
  }
});

test("match charts keep the selected metric, missing values and daily counts on mobile", async ({ page, context }) => {
  await signIn(context, "commerce-admin-fixture", "ADMIN");
  await page.setViewportSize({ width: 390, height: 844 });
  await openPage(page, "/admin/activity/matches?days=30", "Bản đồ và trận đấu");
  const maps = page.getByRole("group", { name: "Lượt chơi và kết quả theo bản đồ" });
  const values = maps.getByRole("figure").locator("strong");
  await expect(values).toHaveText(["3", "2", "1"]);
  await maps.getByRole("combobox").selectOption({ label: "Tỷ trọng chọn" });
  await expect(values).toHaveText(["50%", "33,3%", "16,7%"]);
  await maps.getByRole("combobox").selectOption({ label: "Tỷ lệ có kết quả" });
  await expect(values).toHaveText(["66,7%", "100%", "—"]);
  await expect(maps.getByText("Chưa có trận kết thúc")).toBeVisible();
  await maps.getByRole("button", { name: "Bảng số liệu" }).click();
  await expect(maps.getByRole("table")).toBeVisible();
  await maps.getByRole("button", { name: "Biểu đồ" }).click();
  await expect(values).toHaveText(["66,7%", "100%", "—"]);
  const modes = page.getByRole("table", { name: "Trận bắt đầu theo chế độ và độ khó" });
  await expect.poll(() => modes.evaluate(table => table.scrollWidth <= table.parentElement!.clientWidth)).toBe(true);
  const daily = page.getByRole("group", { name: /Trận bắt đầu theo ngày/ });
  await daily.getByRole("img", { name: "07/12/2026 · 2 trận" }).focus();
  await page.keyboard.press("ArrowRight");
  await expect(daily.getByRole("img", { name: "08/12/2026 · 0 trận" })).toBeFocused();
  const events = page.getByRole("group", { name: "Hoạt động trong trận" });
  await events.getByRole("combobox").selectOption({ label: "Cứu đồng đội" });
  await expect(events.getByRole("figure").locator("strong")).toHaveText(["—", "0"]);
  const loading = page.getByRole("group", { name: "Tải bản đồ và kết nối lại" });
  await expect(loading.getByRole("figure").locator("strong")).toHaveText(["75%", "—"]);
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
});

test("lower match charts keep distinct replay samples, team counts and connection events", async ({ page, context }) => {
  await signIn(context, "commerce-admin-fixture", "ADMIN");
  await page.setViewportSize({ width: 390, height: 844 });
  await openPage(page, "/admin/activity/matches?days=30", "Bản đồ và trận đấu");
  const replay = page.getByRole("group", { name: "Chơi lại theo bản đồ", exact: true });
  await expect(replay).toContainText("3 / 4 lượt");
  await expect(replay).toContainText("1 / 3 lượt");
  await replay.getByRole("button", { name: "Bảng số liệu" }).click();
  await expect(replay.getByRole("table")).toContainText("33,3%");
  await replay.getByRole("button", { name: "Biểu đồ" }).click();
  const wins = page.getByRole("group", { name: "Kết quả theo bản đồ", exact: true });
  await wins.getByRole("combobox").selectOption({ label: "Thời lượng thua TB" });
  await expect(wins.locator("strong")).toHaveText(["10 phút 0 giây", "—"]);
  const teams = page.getByRole("heading", { name: "Số trận theo quy mô đội" }).locator("..");
  await expect(teams.locator("dd")).toHaveText(["2 trận", "1 trận"]);
  await page.getByText("Nhật ký kết nối", { exact: true }).click();
  await expect(page.getByText("4 lượt · 2 trận", { exact: true })).toBeVisible();
  await expect(page.getByText("3 lượt · 2 trận", { exact: true })).toBeVisible();
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
});

test("admin compares departure reasons and sees the actual second-match count", async ({ page, context }) => {
  await signIn(context, "commerce-admin-fixture", "ADMIN");
  await openPage(page, "/admin/activity/matches", "Bản đồ và trận đấu");
  await expect(page.getByText("2 người bắt đầu đúng một trận trong kỳ")).toBeVisible();
  await expect(page.getByText("1 người bắt đầu trận thứ hai")).toBeVisible();
  await page.getByText("Trận bắt đầu theo thời gian", { exact: true }).click();
  const timeline = page.getByRole("table", { name: "Trận bắt đầu theo thời gian" });
  await expect(timeline.getByRole("row", { name: "07/12/2026 2" })).toBeVisible();
  await expect(timeline.getByRole("row", { name: "08/12/2026 0" })).toBeVisible();
  const grouping = page.getByRole("combobox", { name: "Nhóm theo" });
  await grouping.selectOption("week");
  await expect(timeline.getByRole("row", { name: "30/11/2026 – 06/12/2026 4" })).toBeVisible();
  await grouping.selectOption("month");
  await expect(timeline.getByRole("row", { name: "01/12/2026 – 11/12/2026 4" })).toBeVisible();
  await page.getByText("Tỷ trọng chọn bản đồ theo độ khó", { exact: true }).click();
  const shares = page.getByRole("table", { name: "Tỷ trọng chọn bản đồ theo độ khó" });
  const researchNormal = shares.getByRole("row").filter({ hasText: "Cơ sở nghiên cứu" }).filter({ hasText: "Thường" });
  await expect(researchNormal.getByRole("cell", { name: "2 / 3", exact: true })).toBeVisible();
  await expect(researchNormal.getByRole("cell", { name: "66,7%", exact: true })).toBeVisible();
  const startsByMode = page.getByRole("table", { name: "Trận bắt đầu theo chế độ và độ khó" });
  await expect(startsByMode.getByRole("columnheader", { name: "Thường" })).toBeVisible();
  await expect(startsByMode.getByRole("row", { name: /Khám phá/ }).getByRole("cell")).toHaveText(["0", "3", "1", "4"]);
  await expect(startsByMode.getByRole("row", { name: /Thanh trừng/ }).getByRole("cell")).toHaveText(["2", "0", "0", "2"]);
  const disconnectRate = page.getByRole("heading", { name: "Tỷ lệ mất kết nối trong trận" }).locator("..");
  await expect(disconnectRate).toContainText("25%");
  await expect(disconnectRate).toContainText("2 / 8 lượt người chơi");
  const outcomes = page.getByRole("group", { name: "Kết quả theo bản đồ", exact: true });
  await expect(outcomes.getByRole("figure").locator("strong")).toHaveText(["50%", "100%"]);
  await outcomes.getByRole("button", { name: "Bảng số liệu" }).click();
  const results = page.getByRole("table", { name: "Kết quả theo bản đồ", exact: true });
  await expect(results.getByRole("columnheader", { name: "Thời lượng thắng TB" })).toBeVisible();
  await expect(results.getByRole("columnheader", { name: "Thời lượng thua TB" })).toBeVisible();
  await expect(results.getByRole("cell", { name: "20 phút 0 giây" })).toBeVisible();
  await expect(results.getByRole("cell", { name: "10 phút 0 giây" })).toBeVisible();
  await page.getByText("So sánh theo chế độ và độ khó", { exact: true }).click();
  for (const name of ["Lý do rời trận theo chế độ", "Lý do rời trận theo độ khó", "Lý do rời trận theo bản đồ"]) {
    const group = page.getByRole("group", { name, exact: true });
    await expect(group.getByRole("figure").locator("dd")).toHaveText(["2 lượt", "1 lượt", "0 lượt", "1 lượt"]);
    await group.getByRole("button", { name: "Bảng số liệu" }).click();
  }
  const mode = page.getByRole("table", { name: "Lý do rời trận theo chế độ" });
  await expect(mode.getByRole("rowheader", { name: "Khám phá" })).toBeVisible();
  await expect(mode.getByRole("cell", { name: "2", exact: true })).toBeVisible();
  await expect(page.getByRole("table", { name: "Lý do rời trận theo độ khó" })
    .getByRole("rowheader", { name: "Thường" })).toBeVisible();
  await page.getByText("Không chơi lại trong 7 ngày sau khi tự rời", { exact: true }).click();
  await expect(page.getByText("1 / 2 người", { exact: true })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Tỷ lệ rời trận có bằng chứng" })).toBeVisible();
  await expect(page.getByText("40%", { exact: true })).toBeVisible();
  await expect(page.getByText(/2 \/ 5 lượt có kết quả/)).toBeVisible();
  await page.getByText("Cách tính tỷ lệ rời trận", { exact: true }).click();
  await expect(page.getByText("Bỏ 1 lượt vắng mặt chưa rõ lý do khỏi mẫu.")).toBeVisible();
  const mapDepartures = page.getByRole("table", { name: "Lý do rời trận theo bản đồ" });
  await expect(mapDepartures.getByRole("columnheader", { name: "Đã mời ra" })).toBeVisible();
  await expect(mapDepartures.getByText("Thiếu xác nhận mời ra · 1")).toBeVisible();
  await expect(mapDepartures.getByText("1 sau lần kết nối lại thất bại")).toBeVisible();
  await page.getByText("Chơi tiếp sau khi kết thúc hoặc rời trận", { exact: true }).click();
  await expect(page.getByText("Sau khi mất kết nối", { exact: true })).toBeVisible();
  await expect(page.getByText("1 / 1 người quay lại", { exact: true })).toBeVisible();
  await page.getByText("Chế độ và thời gian chơi tiếp", { exact: true }).click();
  const delay = page.getByRole("group", { name: "Chế độ và thời gian chơi tiếp", exact: true });
  await delay.getByRole("combobox").selectOption({ label: "Thời gian trung bình" });
  await expect(delay.locator("strong")).toHaveText("13 phút");
  await delay.getByRole("button", { name: "Bảng số liệu" }).click();
  await expect(page.getByRole("cell", { name: "13 phút", exact: true })).toBeVisible();
  await page.getByText("Kết nối lại theo bản đồ và độ khó", { exact: true }).click();
  const chart = page.getByRole("group", { name: "Kết nối lại theo bản đồ và độ khó", exact: true });
  await expect(chart.locator("strong")).toHaveText(["75%", "0%"]);
  await chart.getByRole("combobox").selectOption({ label: "P50" });
  await expect(chart.locator("strong")).toHaveText(["2,4 giây", "—"]);
  await chart.getByRole("combobox").selectOption({ label: "P95" });
  await expect(chart.locator("strong")).toHaveText(["10 giây", "—"]);
  await chart.getByRole("button", { name: "Bảng số liệu" }).click();
  const reconnect = page.getByRole("table", { name: "Kết nối lại theo bản đồ và độ khó" });
  const normal = reconnect.getByRole("row").filter({ hasText: "Thường" });
  await expect(normal.getByRole("cell", { name: "75%", exact: true })).toBeVisible();
  await expect(normal.getByRole("cell", { name: "2,4 giây", exact: true })).toBeVisible();
  await expect(normal.getByRole("cell", { name: "10 giây", exact: true })).toBeVisible();
  await expect(reconnect.getByRole("row").filter({ hasText: "Khó" }).getByText("—", { exact: true })).toHaveCount(2);
  await expect(page.getByRole("heading", { name: "Bàn giao chủ phòng" })).toBeVisible();
  await expect(page.getByText("Có cả xác nhận và báo lỗi", { exact: true })).toBeVisible();
  await page.getByRole("combobox", { name: "Bản đồ" }).selectOption("Salvage_SciFi");
  await page.getByRole("button", { name: "Áp dụng", exact: true }).click();
  await expect(page.getByText("Chưa có lượt có kết quả và đủ thông tin để tính.")).toBeVisible();
  await expect(page.getByText("Chưa ghi nhận bàn giao trong phạm vi đã chọn.")).toBeVisible();
  await expect(reconnect).toHaveCount(0);
  await expect(startsByMode).toHaveCount(0);
  await expect(disconnectRate).toContainText("Chưa có lượt đủ dữ liệu để tính.");
});

test("public routes and player portal stay within the viewport", async ({ page, context, request }) => {
  await request.post(fixture + "/__portal", { data: {} });
  for (const [path, heading] of [
    ["/", "ECHO PROTOCOL"], ["/topup", "Các gói nạp Credits"],
    ["/this-route-does-not-exist", "Không tìm thấy trang"],
  ]) await openPage(page, path, heading);

  await signIn(context, "portal-fixture", "PLAYER");
  await page.goto("/admin");
  await expect(page).toHaveURL("/dashboard");
  for (const [path, heading] of [
    ["/dashboard", "Tổng quan"], ["/profile", "Hồ sơ"], ["/wallet", "Ví"],
    ["/wallet/history", "Lịch sử thanh toán"], ["/wallet/history/purchases", "Lịch sử mua vật phẩm"],
    ["/wallet/ledger", "Biến động số dư"], ["/wallet/payment/cancel", "Bạn đã rời trang thanh toán"],
  ]) await openPage(page, path, heading);
  await openPage(page, "/dashboard", "Tổng quan");
  const performance = page.getByRole("heading", { name: "Thành tích", exact: true }).locator("..");
  await expect(performance.getByRole("definition")).toHaveText(["9", "4", "44,4%"]);
  const recent = page.getByRole("heading", { name: "Trận gần nhất", exact: true }).locator("..");
  await expect(recent).toContainText("Cơ sở nghiên cứu");
  await expect(recent).toContainText("Thắng");
  await expect(recent.locator("time")).toHaveText("08/12/2026 17:00");
  await expect(page.getByText("275 Credits")).toBeVisible();
  await expect(page.getByText(/Hãy cập nhật ECHO PROTOCOL Windows/)).toHaveCount(0);
  await request.post(fixture + "/__commerce");
  await signIn(context, "commerce-fixture", "PLAYER");
  await openPage(page, "/shop", "Cửa hàng");
  await openPage(page, "/inventory", "Kho đồ");
});

test("admin loading, empty state and retry recover without losing the current filter", async ({ page, context, request }) => {
  const state = (input: Record<string, string | number | boolean>) => request.post(fixture + "/__audit-read", { data: input });
  const path = "/api/admin/users";
  await request.post(fixture + "/__operations");
  await signIn(context, "commerce-admin-fixture", "ADMIN");

  try {
    await state({ path, delay: 1400, empty: true });
    await page.goto("/admin/users?search=absent", { waitUntil: "commit" });
    await expect(page.getByText("Đang tải dữ liệu quản trị…")).toBeVisible();
    await expect(page.getByText("Không tìm thấy người dùng")).toBeVisible();
    await expect(page.getByText("Đang tải dữ liệu quản trị…")).toHaveCount(0);

    await state({ path, status: 503 });
    await page.goto("/admin/users?search=qa");
    await expect(page.getByRole("heading", { name: "Không tải được trang" })).toBeVisible();
    await state({});
    await page.getByRole("button", { name: "Thử lại", exact: true }).click();
    await expect(page.getByRole("link", { name: "Host QA" })).toBeVisible();
    await expect(page).toHaveURL("/admin/users?search=qa");
  } finally {
    await state({});
  }
});


test("public and player pages show a recoverable message during a backend outage", async ({ page, context, request }) => {
  const state = (path?: string) => request.post(fixture + "/__audit-read", { data: { path, status: 503 } });
  const unavailable = page.getByRole("heading", { name: "Không thể tải dữ liệu" });
  try {
    await state("/api/payments/catalog");
    await page.goto("/topup");
    await expect(unavailable).toBeVisible();
    await state();
    await page.getByRole("button", { name: "Thử lại", exact: true }).click();
    await expect(page.getByRole("heading", { name: "Các gói nạp Credits" })).toBeVisible();
    await expect(page).toHaveURL("/topup");

    await request.post(fixture + "/__portal", { data: {} });
    await signIn(context, "portal-fixture", "PLAYER");
    await state("/api/player/me");
    await page.goto("/wallet?product=WALLET_COIN_750");
    await expect(unavailable).toBeVisible();
    await state();
    await page.getByRole("button", { name: "Thử lại", exact: true }).click();
    await expect(page.getByRole("heading", { name: "750 Credits" })).toBeVisible();
    await expect(page).toHaveURL("/wallet?product=WALLET_COIN_750");
  } finally {
    await state();
  }
});
