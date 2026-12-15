import { expect, test, type BrowserContext, type Page } from "@playwright/test";

const origin = "http://127.0.0.1:3421";
const fixture = "http://127.0.0.1:3422";
const room = "14000000-0000-0000-0000-000000000001";
const match = "14000000-0000-0000-0000-000000000002";
const host = "14000000-0000-0000-0000-000000000003";
const order = "14000000-0000-0000-0000-000000000005";
const reason = "Xác nhận thao tác từ bộ kiểm thử";
const paymentReturn = "/wallet/payment/return";

test("old team profiles distinguish measured time from incomplete objectives", async ({ page, request }) => {
  await signIn(page.context(), "ADMIN");
  for (const objective of ["complete", "missing"]) {
    await request.post(fixture + "/__operations", { data: { oldClose: true, objective } });
    await page.goto("/admin/matches/" + match);
    await page.getByText("Cấu hình và điều chỉnh độ khó", { exact: true }).click();
    await page.getByText("Hồ sơ đội", { exact: true }).click();
    const value = objective === "complete" ? "125" : "Chưa có dữ liệu";
    await expect(page.getByText("Thời gian mục tiêu (giây) · " + value, { exact: true })).toBeVisible();
    await expect(page.getByText(objective === "complete" ? /Điểm đã lưu giữ nguyên/ : /Thiếu mốc bắt đầu/)).toBeVisible();
    await expect(page.getByText(/chưa cấu hình giai đoạn mục tiêu/)).toHaveCount(0);
  }
});

test("two contexts refresh balance and level once on return, then on demand", async ({ page, browser, request }) => {
  const admin = await browser.newContext();
  await request.post(fixture + "/__operations");
  await request.post(fixture + "/__portal", { data: { mode: "sync" } });
  const reads = async () => (await (await request.get(fixture + "/__operations")).json()).data.profileReads;
  try {
    await signIn(page.context(), "PLAYER");
    await signIn(admin, "ADMIN");
    await page.goto("/dashboard");
    await expect(page.getByText("100 Credits", { exact: true })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Cấp 1", exact: true })).toBeVisible();
    const before = await reads();
    const other = await admin.newPage();
    await other.goto(origin + "/admin");
    const grant = async (path: string, amount: number) => {
      const result = await admin.request.post(origin + "/api/bff/admin/users/" + host + "/" + path, {
        headers: { origin }, data: { amount, reason, requestId: crypto.randomUUID() },
      });
      expect(result.status()).toBe(200);
    };
    await grant("wallet/credit", 250);
    await grant("experience", 500);
    await page.bringToFront();
    await page.evaluate(() => {
      window.dispatchEvent(new Event("focus"));
      document.dispatchEvent(new Event("visibilitychange"));
      window.dispatchEvent(new Event("focus"));
    });
    await expect(page.getByText("350 Credits", { exact: true })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Cấp 2", exact: true })).toBeVisible();
    expect(await reads()).toBe(before + 1);
    await grant("wallet/credit", 10);
    await page.getByRole("button", { name: "Cập nhật dữ liệu" }).click();
    await expect(page.getByText("360 Credits", { exact: true })).toBeVisible();
    expect(await reads()).toBe(before + 2);
  } finally {
    await admin.close();
    await request.post(fixture + "/__portal", { data: {} });
  }
});

test("dashboard and map report keep distinct scopes through match logs", async ({ page, request }) => {
  await request.post(fixture + "/__operations");
  await signIn(page.context(), "ADMIN");
  for (const days of [1, 7, 30, 90]) {
    await page.goto("/admin?days=" + days);
    await expect(page.getByRole("link", { name: "Xem hoạt động người chơi" })).toHaveAttribute("href", "/admin/activity?days=" + days);
  }
  await page.getByRole("link", { name: /Trận đã bắt đầu/ }).click();
  await expect(page.getByText("Vận hành · Tất cả trận đã bắt đầu")).toBeVisible();
  const filters = async () => (await (await request.get(fixture + "/__operations")).json()).data.matchFilters;
  expect(await filters()).toMatchObject({ reportScope: "operations", observedAtUtc: "2026-12-08T10:00:00Z" });
  await page.goto("/admin");
  await page.getByRole("link", { name: /Hết hạn, chưa có kết quả/ }).click();
  await expect(page.getByText("Hết hạn, chưa có kết quả", { exact: true })).toBeVisible();
  expect(await filters()).toMatchObject({ reportScope: "operations", operationState: "expired" });
  for (const [name, reportScope] of [[/trận bắt đầu/i, "officialStarts"], [/Xem trận trong kỳ/, "officialResults"]] as const) {
    await page.goto("/admin/activity/matches?days=30&map=SciFi&difficulty=NORMAL");
    await page.getByRole("link", { name }).click();
    await expect(page.getByText(/Thống kê chính thức · Theo ngày/)).toBeVisible();
    expect(await filters()).toMatchObject({ reportScope, maps: "SciFi", difficulties: "NORMAL",
      observedAtUtc: "2026-12-11T10:00:00Z", [reportScope === "officialStarts" ? "startedFrom" : "endedFrom"]: "2026-11-12" });
  }
});

async function signIn(context: BrowserContext, role: "PLAYER" | "ADMIN") {
  const payload = Buffer.from(JSON.stringify({ sub: role === "ADMIN" ? "commerce-admin-fixture" : "commerce-fixture",
    unique_name: role, role, exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: origin }]);
}

async function confirmation(page: Page, accept: boolean, expected: string) {
  const dialog = page.getByRole("dialog", { name: "Mời 1 người ra khỏi phòng", exact: true });
  await expect(dialog).toContainText(expected);
  await expect(dialog).toContainText("Những người đã chọn sẽ rời phòng khi game xử lý yêu cầu.");
  await expect(dialog).toContainText(reason);
  await dialog.getByRole("button", { name: accept ? "Xác nhận" : "Hủy", exact: true }).click();
}

test("payment errors are readable and retry uses the existing order", async ({ page, context, request }) => {
  await request.post(fixture + "/__commerce");
  await signIn(context, "PLAYER");
  let orderAttempts = 0;
  let checkoutAttempts = 0;
  const keys: string[] = [];
  await page.route("**/api/bff/payments/orders", (route) => {
    keys.push(route.request().postDataJSON().idempotencyKey);
    return ++orderAttempts === 1
      ? route.fulfill({ status: 500, json: { success: false, message: "Internal order diagnostic" } })
      : route.fulfill({ json: { success: true, data: { paymentOrderId: order } } });
  });
  await page.route("**/api/bff/payments/orders/" + order + "/checkout", (route) => ++checkoutAttempts === 1
    ? route.fulfill({ status: 503, json: { success: false, errorCode: "PAYMENT_PROVIDER_UNAVAILABLE", message: "Internal checkout diagnostic" } })
    : route.fulfill({ json: { success: true, data: { checkoutUrl: "https://checkout.example.test/pay" } } }));
  await page.route("https://checkout.example.test/pay", (route) => route.fulfill({ body: "Trang thanh toán thử" }));

  await page.goto("/wallet");
  const button = page.getByRole("button", { name: "Nạp Credits" }).first();
  await button.focus();
  await page.keyboard.press("Enter");
  await expect(page.getByRole("alert").filter({ hasText: "Chưa tạo được đơn thanh toán. Hãy thử lại." })).toBeVisible();
  await button.click();
  await expect(page.getByRole("alert").filter({ hasText: "Cổng thanh toán tạm thời gián đoạn. Hãy thử lại sau." })).toBeVisible();
  await expect(page.getByRole("link", { name: "Xem lịch sử thanh toán" })).toBeVisible();
  expect(keys[0]).toBe(keys[1]);
  await button.click();
  await expect(page).toHaveURL("https://checkout.example.test/pay");
  expect(orderAttempts).toBe(2);
  expect(checkoutAttempts).toBe(2);
});

test("room signals refresh per player and never override a departure or closed match", async ({ page, context, request }) => {
  await signIn(context, "ADMIN");
  const setup = (guestSignal?: string, expiredMatch = false) =>
    request.post(fixture + "/__operations", { data: { inProgress: true, guestSignal, expiredMatch } });
  await setup();
  await page.goto("/admin/rooms/" + room);
  const hostRow = page.getByRole("listitem").filter({ hasText: "host-qa" });
  const guestRow = page.getByRole("listitem").filter({ hasText: "guest-qa" });
  await expect(hostRow.getByText("Đang kết nối")).toHaveAttribute("data-tone", "positive");
  await expect(guestRow.getByText("Chưa có dữ liệu")).toBeVisible();

  await setup("stale");
  await page.goto("/admin/matches/" + match);
  await expect(guestRow.getByText("Mất tín hiệu")).toHaveAttribute("data-tone", "pending");
  await guestRow.getByText("Chi tiết kết nối").click();
  await expect(guestRow.getByText(/Tín hiệu phòng gần nhất/)).toBeVisible();
  await setup("recent");
  await expect(guestRow.getByText("Đang kết nối")).toBeVisible({ timeout: 16000 });
  await setup("left");
  await page.reload();
  await expect(guestRow.getByText("Đã rời trận")).toHaveAttribute("data-tone", "negative");
  await expect(hostRow.getByText("Đang kết nối")).toBeVisible();

  await setup("recent", true);
  await page.reload();
  await expect(page.getByText("Không còn hoạt động", { exact: true })).toBeVisible();
  await expect(page.getByText("Đang kết nối", { exact: true })).toHaveCount(0);
});

test("room statuses reflect a running match and a room expired without an admin request", async ({ page, context, request }) => {
  await signIn(context, "ADMIN");
  await request.post(fixture + "/__operations", { data: { inProgress: true } });
  await page.goto("/admin/matches?tab=matches");
  await expect(page.getByRole("table", { name: "Trận đấu" }).getByText("Đang diễn ra", { exact: true })).toBeVisible();
  await page.goto("/admin/matches?tab=rooms");
  await expect(page.getByRole("table", { name: "Phòng" }).getByText("Đang diễn ra", { exact: true })).toBeVisible();
  await page.goto("/admin/rooms/" + room);
  await expect(page.getByText("Đang diễn ra", { exact: true })).toBeVisible();

  await request.post(fixture + "/__operations", { data: { inProgress: true, expiredRoom: true } });
  await page.goto("/admin/rooms/" + room);
  await expect(page.getByText("Phòng đã hết hạn", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Đóng phòng" })).toHaveCount(0);
  await expect(page.getByRole("checkbox", { name: "Chọn guest-qa" })).toHaveCount(0);

  await request.post(fixture + "/__operations", { data: { inProgress: true, expiredMatch: true } });
  await page.goto("/admin/matches?tab=matches");
  await expect(page.getByRole("table", { name: "Trận đấu" }).getByText("Không còn hoạt động", { exact: true })).toBeVisible();
  await page.goto("/admin/matches/" + match);
  await expect(page.getByText("Không còn hoạt động", { exact: true })).toBeVisible();
  await expect(page.getByRole("checkbox", { name: "Chọn guest-qa" })).toHaveCount(0);
  await expect(page.locator("select option").filter({ hasText: "Dừng trận" })).toHaveCount(0);

  await request.post(fixture + "/__operations", { data: { naturalClose: true } });
  await page.goto("/admin/rooms/" + room);
  await expect(page.getByText("Phòng hết thời gian chờ kết nối.")).toBeVisible();
  await expect(page.getByText("Đã đóng", { exact: true })).toBeVisible();
  await expect(page.getByText("ROOM_LEASE_EXPIRED", { exact: true })).toBeHidden();
  await expect(page.getByText(/Chưa có xác nhận từ chủ phòng/)).toHaveCount(0);
});

test("payment return follows the backend from paid to fulfilled, with no stale waiting notice", async ({ page, context, request }) => {
  await request.post(fixture + "/__commerce");
  await signIn(context, "PLAYER");
  await page.addInitScript((id) => sessionStorage.setItem("echo.pendingPaymentOrderId", id), order);
  let fulfilled = false;
  await page.route("**/api/bff/payments/orders/" + order,
    (route) => route.fulfill({ json: { success: true, data: { paymentOrderId: order, status: fulfilled ? "FULFILLED" : "PAID", fulfillmentKind: "WALLET_CREDIT" } } }));
  await page.route("**/api/bff/player/profile", (route) => route.fulfill({ json: { success: true, data: { walletBalance: 250 } } }));
  await page.goto(paymentReturn + "?status=FULFILLED");
  await expect(page.getByRole("heading", { name: "Đã nhận tiền · Đang xử lý đơn" })).toBeVisible();
  await expect(page.getByText("Số dư mới 250 Credits")).toHaveCount(0);
  fulfilled = true;
  await expect(page.getByRole("heading", { name: "Đã cộng Credits" })).toBeVisible();
  await expect(page.getByText("Số dư mới 250 Credits")).toBeVisible();
  await expect(page.getByText("Đang kiểm tra kết quả thanh toán của bạn.")).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Xem chi tiết đơn" })).toHaveAttribute("href", "/wallet/history/" + order);
});

test("payment return retries a failed lookup and handles cancelled, expired and item orders", async ({ page, context, request }) => {
  await request.post(fixture + "/__commerce");
  await signIn(context, "PLAYER");
  await page.addInitScript((id) => sessionStorage.setItem("echo.pendingPaymentOrderId", id), order);
  let state = "ERROR";
  await page.route("**/api/bff/payments/orders/" + order, (route) => {
    if (state === "ERROR") return route.fulfill({ status: 503, json: { success: false } });
    return route.fulfill({ json: { success: true, data: { paymentOrderId: order, status: state, fulfillmentKind: "INVENTORY_ITEM" } } });
  });
  await page.goto(paymentReturn);
  await expect(page.getByRole("alert").filter({ hasText: "Không thể kiểm tra trạng thái đơn" })).toBeVisible();
  state = "CANCELLED";
  await page.getByRole("button", { name: "Kiểm tra lại" }).click();
  await expect(page.getByRole("heading", { name: "Đơn thanh toán đã hủy" })).toBeVisible();
  state = "EXPIRED";
  await page.reload();
  await expect(page.getByRole("heading", { name: "Đơn thanh toán đã hết hạn" })).toBeVisible();
  state = "FULFILLED";
  await page.reload();
  await expect(page.getByRole("heading", { name: "Đã thêm vật phẩm vào kho đồ" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Xem kho đồ" })).toBeVisible();
  await expect(page.getByText(/Số dư mới/)).toHaveCount(0);
});

test("stop match confirms room closure, sends one action and waits for host acknowledgement", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations", { data: { inProgress: true } });
  await signIn(context, "ADMIN");
  await page.goto("/admin/matches/" + match);
  const select = page.getByRole("combobox", { name: "Thao tác" });
  await select.selectOption("STOP_MATCH");
  const form = page.locator("form").filter({ has: select });
  await form.getByLabel("Lý do").fill(reason);
  await form.getByRole("button", { name: "Xác nhận" }).click();
  const dialog = page.getByRole("dialog", { name: "Dừng trận" });
  await expect(dialog).toContainText("đóng phòng");
  await expect(dialog).toContainText("về menu chính");
  await dialog.getByRole("button", { name: "Xác nhận" }).click();
  await expect(page.getByText("Đã dừng", { exact: true })).toBeVisible();
  await expect(page.getByText(/Chưa có xác nhận từ chủ phòng/)).toBeVisible();
  await expect(select.locator("option[value=STOP_MATCH]")).toHaveCount(0);
  await request.post(fixture + "/__operations/ack");
  await expect(page.getByText(/Chủ phòng đã xác nhận lúc/)).toBeVisible({ timeout: 10000 });
  const { writes } = (await (await request.get(fixture + "/__operations")).json()).data;
  expect(writes).toEqual([{ path: "/api/admin/moderation/" + match, action: "STOP_MATCH", reason }]);
});

test("inactive moderation requests retain missing acknowledgements without waiting forever", async ({ page, context, request }) => {
  await signIn(context, "ADMIN");
  await request.post(fixture + "/__operations", { data: { inProgress: true, oldClose: true, oldKick: true } });
  for (const path of ["/admin/rooms/" + room, "/admin/matches/" + match]) {
    await page.goto(path);
    await expect(page.getByText("Đã đóng · Thiếu xác nhận từ chủ phòng", { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Kiểm tra xác nhận" })).toHaveCount(0);
    await expect(page.getByText(/Chủ phòng đã xác nhận lúc/)).toHaveCount(0);
  }
  await expect(page.getByText("Phiên đã kết thúc · Chưa xác nhận mời ra", { exact: true })).toHaveCount(2);
  await expect(page.getByText(/Đang chờ mời ra|Chờ chủ phòng xác nhận/)).toHaveCount(0);
  await request.post(fixture + "/__operations/ack");
  await page.reload();
  await expect(page.getByText(/Chủ phòng đã xác nhận lúc/)).toBeVisible();
  await request.post(fixture + "/__operations", { data: { expiredMatch: true, oldKick: true, confirmed: true } });
  await page.reload();
  await expect(page.getByText("Đã mời ra khỏi phòng", { exact: true })).toBeVisible();
});

test("late telemetry links to the waiting queue and partially scored matches stay locked", async ({ page, context, request }) => {
  await signIn(context, "ADMIN");
  await request.post(fixture + "/__operations", { data: { profileIssues: true, jobStatus: "WAITING" } });
  await page.goto("/admin/matches?tab=matches");
  await page.getByRole("link", { name: "1 trận chờ dữ liệu từ 5 phút" }).click();
  await expect(page.getByRole("combobox", { name: "Trạng thái", exact: true })).toHaveValue("waiting");
  await expect(page.getByText("Hệ thống sẽ tự thử lại.")).toBeVisible();
  await request.post(fixture + "/__operations", { data: { oldClose: true, profileIssues: true, jobError: "PARTIAL_SCORES" } });
  await page.goto("/admin/matches/" + match);
  await page.getByText("Cấu hình và điều chỉnh độ khó", { exact: true }).click();
  await expect(page.getByText("Đã ghi một phần điểm, cần đối soát", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Xử lý lại hồ sơ trận" })).toHaveCount(0);
});

test("legacy profile failures have their own filter and missing evidence blocks retry", async ({ page, context, request }) => {
  await signIn(context, "ADMIN");
  await request.post(fixture + "/__operations", { data: { oldClose: true, profileIssues: true, jobError: "MATCH_OR_TELEMETRY_PENDING" } });
  await page.goto("/admin/matches/profile-jobs?reason=MATCH_OR_TELEMETRY_PENDING");
  await expect(page.getByLabel("Lý do")).toHaveValue("MATCH_OR_TELEMETRY_PENDING");
  await expect(page.getByRole("cell").filter({ hasText: "Chưa đủ kết quả hoặc dữ liệu trận" })).toBeVisible();
  await page.goto("/admin/matches/" + match);
  await page.getByText("Cấu hình và điều chỉnh độ khó", { exact: true }).click();
  await expect(page.getByText(/Chưa thể xử lý lại/)).toBeVisible();
  await expect(page.getByRole("button", { name: "Xử lý lại hồ sơ trận" })).toHaveCount(0);
});

test("admin distinguishes closing, confirmation and technical evidence", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations");
  await signIn(context, "ADMIN");
  await page.goto("/admin");
  await expect(page.getByText("Người hoạt động gần đây (ước tính)")).toBeVisible();
  await page.getByRole("link", { name: /Phòng đang mở/ }).click();
  await expect(page).toHaveURL(/activeOnly=true/);
  await expect(page.getByText("Đang mở", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("Kết nối Photon", { exact: true })).toBeHidden();
  await page.getByRole("link", { name: "room-qa", exact: true }).click();
  await expect(page).toHaveURL(new RegExp("/admin/rooms/" + room));
  await page.getByRole("checkbox", { name: "Chọn guest-qa" }).check();
  await page.getByLabel("Lý do mời ra khỏi phòng (10–500 ký tự)").fill(reason);
  await page.getByRole("button", { name: "Mời 1 người đã chọn ra khỏi phòng" }).click();
  await confirmation(page, false, "guest-qa");
  expect((await (await request.get(fixture + "/__operations")).json()).data.writes).toEqual([]);
  await page.getByRole("button", { name: "Mời 1 người đã chọn ra khỏi phòng" }).click();
  await confirmation(page, true, "guest-qa");
  await expect(page.getByRole("link", { name: "Xem lịch sử can thiệp" })).toBeVisible();
  await expect(page.getByText("Đang chờ mời ra", { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Xem lịch sử can thiệp" }).click();
  await expect(page).toHaveURL(new RegExp("/admin/matches/" + match + ".*#moderation-history"));
  await expect(page.getByRole("cell", { name: "Đã gửi yêu cầu · Chờ chủ phòng xác nhận" })).toBeVisible();
  await page.goBack();

  await page.getByRole("button", { name: "Đóng phòng", exact: true }).click();
  const close = page.getByRole("dialog", { name: "Đóng phòng" });
  await expect(close.getByText("room-qa", { exact: true })).toBeVisible();
  await close.getByLabel("Lý do đóng").fill(reason);
  await close.getByRole("button", { name: "Hủy" }).click();
  expect((await (await request.get(fixture + "/__operations")).json()).data.writes).toHaveLength(1);
  await page.getByRole("button", { name: "Đóng phòng", exact: true }).click();
  await close.getByLabel("Lý do đóng").fill(reason);
  await close.getByRole("button", { name: "Xác nhận đóng phòng" }).click();
  await expect(page.locator(".portal-status").filter({ hasText: "Đã đóng trên hệ thống · Chưa có xác nhận từ chủ phòng" })).toBeVisible();
  await expect(page.getByText(/Chủ phòng đã xác nhận lúc/)).toHaveCount(0);
  const refresh = page.getByRole("button", { name: "Kiểm tra xác nhận" });
  await expect(refresh).toBeVisible();
  await request.post(fixture + "/__operations/ack");
  await expect(page.getByText("Đã đóng", { exact: true })).toBeVisible({ timeout: 10000 });
  await expect(refresh).toHaveCount(0);
  await expect(page.getByText(/Chủ phòng đã xác nhận lúc/)).toBeVisible();
  await expect(page.getByText("Kết nối Photon", { exact: true })).toBeHidden();
  await page.locator("summary").filter({ hasText: /^Chi tiết kỹ thuật$/ }).last().click();
  await expect(page.getByText("Kết nối Photon", { exact: true })).toBeVisible();
  await expect(page.locator("details").filter({ hasText: "Kết nối Photon" })).toContainText(reason);
  expect((await (await request.get(fixture + "/__operations")).json()).data.writes).toHaveLength(2);
});

test("dashboard keeps room and match data when payments are unavailable", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations", { data: { inProgress: true, paymentsUnavailable: true } });
  await signIn(context, "ADMIN");
  await page.goto("/admin");
  await expect(page.getByRole("link", { name: /Trận đang diễn ra/ })).toContainText("1");
  await expect(page.getByText("Internal fixture diagnostic")).toHaveCount(0);
  const finance = page.getByRole("region", { name: "Nạp tiền và mua vật phẩm" });
  const period = page.getByRole("combobox", { name: "Khoảng thời gian" });
  await expect(period).toHaveValue("30");
  await expect(finance.getByRole("heading", { level: 3 })).toHaveCount(2);
  await expect(finance.getByText("Tiền nạp đã xác nhận", { exact: true }).locator("..")).toContainText(/50[. ]000/);
  await expect(finance.getByText("Credits đã cộng từ nạp").locator("..")).toContainText("500");
  await expect(finance.getByText("Credits đã chi mua vật phẩm").locator("..")).toContainText("100 Credits");
  await expect(finance.getByText("Vật phẩm bán chạy nhất").locator("..")).toContainText("Field Scanner");
  await expect(finance.getByText("Người chơi đã nạp, chưa mua")).toHaveCount(0);
  await expect(page.getByRole("heading", { name: "Hoạt động trong game" })).toBeVisible();
  await expect(page.getByRole("link", { name: /Trận cần xem/ })).toHaveAttribute("href", /missingResultOnly=true/);
  for (const [label, route, filter, value] of [
    ["Chi tiết nạp tiền", "/admin/payments", "dateBy", "paid"],
    ["Giao dịch cần kiểm tra", "/admin/payments", "status", "PAID"],
    ["Chi tiết mua vật phẩm", "/admin/purchases", "", ""],
  ]) {
    const href = await page.getByRole("link", { name: new RegExp(label) }).getAttribute("href");
    const target = new URL(href!, origin);
    expect(target.pathname).toBe(route);
    expect(target.searchParams.get("fromUtc")).toBe("2026-11-09T17:00:00Z");
    expect(target.searchParams.get("toUtc")).toBe("2026-12-09T00:00:00Z");
    if (filter) expect(target.searchParams.get(filter)).toBe(value);
  }
  await expect(page.getByRole("navigation", { name: "Thao tác nhanh" })).toHaveCount(0);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);
  if (process.env.ECHO_FINANCE_SCREENSHOTS)
    await page.screenshot({ path: process.env.ECHO_FINANCE_SCREENSHOTS + "/overview-" + test.info().project.name + ".png", fullPage: true });
  await period.selectOption("7");
  await expect(page).toHaveURL(/days=7$/);
  await expect(finance.getByRole("link", { name: "Chi tiết nạp tiền" })).toHaveAttribute("href", /2026-12-02T17/);
  await period.selectOption("30");
  await expect(page).toHaveURL(/days=30$/);

  await request.post(fixture + "/__operations", { data: { inProgress: true } });
  await request.post(fixture + "/__audit-read", { data: { path: "/api/admin/finance", status: 503 } });
  try {
    await page.getByRole("button", { name: "Làm mới" }).click();
    await expect(finance.getByRole("status")).toHaveText("Chưa tải được dữ liệu");
    await expect(page.getByText("Thiếu số liệu thanh toán")).toBeVisible();
    await expect(page.getByRole("link", { name: /Trận đang diễn ra/ })).toContainText("1");
    await expect(page.getByRole("heading", { name: "Hoạt động trong game" })).toBeVisible();
  } finally {
    await request.post(fixture + "/__audit-read", { data: {} });
  }
  await page.getByRole("button", { name: "Làm mới" }).click();
  await expect(finance.getByText("Tiền nạp đã xác nhận", { exact: true })).toBeVisible();
  await finance.getByRole("link", { name: "Xem báo cáo" }).click();
  await expect(page).toHaveURL(/\/admin\/finance\?days=30$/);
  await expect(page.getByText("Người chơi đã nạp, chưa mua · 1", { exact: true })).toBeVisible();
});

test("room and match tabs keep separate counts and the dashboard live scope", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations", { data: { duplicateRooms: true, inProgress: true } });
  await signIn(context, "ADMIN");
  await page.goto("/admin/matches");
  const tabs = page.getByRole("navigation", { name: "Mục phòng và trận đấu" });
  await expect(tabs.getByRole("link", { name: "Phòng", exact: true })).toHaveAttribute("aria-current", "page");
  const rooms = page.getByRole("table", { name: "Phòng", exact: true });
  const links = rooms.getByRole("link", { name: "room-qa" });
  await expect(links).toHaveCount(2);
  expect(await links.nth(0).getAttribute("href")).not.toEqual(await links.nth(1).getAttribute("href"));
  await expect(rooms.getByText("old-host-qa")).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Phân trang" })).toHaveCount(0);
  await tabs.getByRole("link", { name: "Trận đấu", exact: true }).click();
  await expect(page.getByText("2 trận phù hợp", { exact: true })).toBeVisible();
  await expect(rooms).toHaveCount(0);
  await page.goto("/admin");
  await page.getByRole("link", { name: /Trận đang diễn ra/ }).click();
  await expect(page).toHaveURL(url => url.searchParams.get("liveOnly") === "true");
  await expect(page.getByText("1 trận phù hợp", { exact: true })).toBeVisible();
  await expect(page.getByRole("table", { name: "Trận đấu" }).getByRole("link")).toHaveCount(1);
  await page.goto("/admin/matches?view=rooms");
  await expect(rooms.getByRole("link")).toHaveCount(1);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  await page.goto("/admin/rooms/" + room + "?matchId=" + match);
  await expect(page).toHaveURL(new RegExp("/admin/matches/" + match));
  await expect(page.getByRole("heading", { name: "Chi tiết trận đấu" })).toBeVisible();
});

test("room summary reports real regions and keeps its period across room filters", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations", { data: { inProgress: true } });
  await signIn(context, "ADMIN");
  await page.goto("/admin/matches?tab=rooms&search=room-qa&activeOnly=true");
  await expect(page.getByText("Phòng đã đóng", { exact: true }).locator("..")).toContainText("8");
  await expect(page.getByText("Đóng khi chưa từng bắt đầu trận", { exact: true }).locator("..")).toContainText("4");
  await expect(page.getByText("Chủ phòng rời phòng", { exact: true }).locator("..")).toContainText("3");
  const regionChart = page.getByRole("group", { name: "Khu vực kết nối thực tế" });
  await expect(regionChart.locator("li").filter({ hasText: "Singapore" })).toContainText("8");
  await regionChart.getByRole("combobox").selectOption({ label: "Trận đã bắt đầu" });
  await expect(regionChart.locator("li").filter({ hasText: "Singapore" })).toContainText("11");
  await regionChart.getByRole("button", { name: "Bảng số liệu" }).click();
  const regions = page.getByRole("table", { name: "Khu vực kết nối thực tế" });
  await expect(regions.getByRole("row", { name: /Singapore/ }).getByRole("cell", { name: "11", exact: true })).toBeVisible();
  await expect(regions.getByRole("rowheader", { name: "Chưa ghi nhận khu vực" })).toBeVisible();
  await expect(regions).not.toContainText("asia");
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

  const period = page.getByRole("navigation", { name: "Khoảng thời gian thống kê phòng" });
  await period.getByRole("link", { name: "7 ngày" }).click();
  await expect(page).toHaveURL(url => url.searchParams.get("roomDays") === "7"
    && url.searchParams.get("search") === "room-qa" && url.searchParams.get("activeOnly") === "true");
  await expect(period.getByRole("link", { name: "7 ngày" })).toHaveAttribute("aria-current", "page");
  await expect(page.getByText("Đóng khi chưa từng bắt đầu trận", { exact: true }).locator("..")).toContainText("1");
  await expect(page.getByRole("table", { name: "Phòng", exact: true }).getByRole("link", { name: "room-qa" })).toBeVisible();

  await request.post(fixture + "/__audit-read", { data: { path: "/api/admin/rooms/activity", status: 503 } });
  try {
    await page.reload();
    await expect(page.getByText("Chưa tải được thống kê phòng.", { exact: true })).toBeVisible();
    await expect(page.getByRole("table", { name: "Phòng", exact: true })).toBeVisible();
  } finally {
    await request.post(fixture + "/__audit-read", { data: {} });
  }
});

test("Salvage filters and profile issues link to an independent match detail", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations", { data: { salvage: true, profileIssues: true } });
  await signIn(context, "ADMIN");
  await page.goto("/admin/matches?tab=matches");
  await page.getByRole("button", { name: "Bộ lọc trận đấu" }).click();
  const filters = page.getByRole("dialog", { name: "Lọc Trận đấu" });
  const apply = filters.getByRole("button", { name: "Áp dụng bộ lọc" });
  if (page.viewportSize()!.width >= 1024) {
    await expect(apply).toBeInViewport();
    await filters.getByText("Lọc theo mã và ngày", { exact: true }).click();
    await expect(apply).toBeInViewport();
  }
  await filters.getByRole("checkbox", { name: /Thu hồi/ }).check();
  await apply.click();
  await expect(page).toHaveURL(url => url.searchParams.get("maps") === "Salvage_SciFi");
  await expect(page.getByRole("table", { name: "Trận đấu" }).getByText("Thắng", { exact: true })).toBeVisible();
  await page.goto("/admin");
  await expect(page.getByRole("link", { name: /Phòng đang mở/ })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Phòng gần đây" })).toHaveCount(0);
  await expect(page.locator('a[href*="/profile-jobs"]')).toHaveCount(0);
  await page.goto("/admin/matches?tab=matches");
  await page.getByRole("link", { name: "Hồ sơ AI cần kiểm tra", exact: true }).click();
  await expect(page.getByRole("link", { name: "← Trận đấu" })).toHaveAttribute("href", "/admin/matches?tab=matches");
  await expect(page.getByText("2 hồ sơ cần kiểm tra")).toBeVisible();
  await expect(page.getByText("Không tìm thấy trận").first()).toBeVisible();
  await page.getByLabel("Lý do").selectOption({ label: "Lỗi xử lý khác" });
  await page.getByRole("button", { name: "Áp dụng bộ lọc", exact: true }).click();
  await expect(page.getByText("1 hồ sơ cần kiểm tra")).toBeVisible();
  await expect(page.getByRole("cell").filter({ hasText: "Lỗi xử lý khác" })).toBeVisible();
  await expect(page.getByText("DbUpdateException", { exact: true })).toBeHidden();
  await page.getByLabel("Trạng thái").selectOption("failed");
  await page.getByLabel("Lý do").selectOption("TERMINAL_TELEMETRY_MISSING");
  await page.getByText("Lọc thêm", { exact: true }).click();
  await page.getByLabel("Số lần thử tối thiểu").fill("20");
  await page.getByRole("button", { name: "Áp dụng bộ lọc", exact: true }).click();
  await expect(page.getByText("1 hồ sơ cần kiểm tra")).toBeVisible();
  await expect(page.getByText("TERMINAL_TELEMETRY_MISSING", { exact: true })).toBeHidden();
  await expect(page.getByRole("button", { name: /Xử lý lại/ })).toHaveCount(0);
  await expect(page.getByText("20 lần thử", { exact: true })).toBeHidden();
  await page.getByText("Chi tiết xử lý", { exact: true }).click();
  await expect(page.getByText("20 lần thử", { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Xem trận room-qa", exact: true }).click();
  await expect(page).toHaveURL(new RegExp("/admin/matches/" + match));
  await expect(page.getByRole("heading", { name: "Chi tiết trận đấu" })).toBeVisible();
  await expect(page.getByText("Thắng", { exact: true })).toBeVisible();
  await expect(page.getByText("Chờ xử lý", { exact: true })).toBeVisible();
  await expect(page.getByText("10 phút", { exact: true })).toBeVisible();
  await page.getByText("Cấu hình và điều chỉnh độ khó", { exact: true }).click();
  await expect(page.getByText("Mặc định trong game · Trận thường", { exact: true })).toBeVisible();
  await expect(page.getByText("Trận thử nghiệm", { exact: true })).toHaveCount(0);
  await page.getByRole("link", { name: "← Hồ sơ AI cần kiểm tra" }).click();
  await expect(page).toHaveURL(url => url.searchParams.get("status") === "failed" && url.searchParams.get("minAttempts") === "20");
  expect((await (await request.get(fixture + "/__operations")).json()).data.writes).toEqual([]);
});

test("unknown labels and account identifiers stay in technical details", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations", { data: { inProgress: true, legacyMetadata: true } });
  await signIn(context, "ADMIN");
  await page.goto("/admin/matches?tab=matches");
  await expect(page.getByText("Bản đồ chưa xác định")).toBeVisible();
  await expect(page.getByText(/OLD_(MAP|DIFFICULTY)_INTERNAL/)).toHaveCount(0);
  await page.goto("/admin/matches/" + match);
  await expect(page.getByText(/Bản đồ chưa xác định.*Độ khó chưa xác định/)).toBeVisible();
  await expect(page.getByRole("link", { name: "Tài khoản chưa có tên" })).toBeVisible();
  await expect(page.getByText("14000000-0000-0000-0000-000000000004", { exact: false })).toBeHidden();
  await page.getByText("Cấu hình và điều chỉnh độ khó", { exact: true }).click();
  await expect(page.getByText(/OLD_CONFIGURATION_INTERNAL/).first()).toBeHidden();
  await page.locator("summary").filter({ hasText: /^Chi tiết kỹ thuật$/ }).last().click();
  await expect(page.getByText("Mã cấu hình · OLD_CONFIGURATION_INTERNAL", { exact: true })).toBeVisible();
});

test("the account review flag remains actionable outside the history window", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations", { data: { isFlagged: true } });
  await signIn(context, "ADMIN");
  await page.goto("/admin/users/" + host + "?tab=intervention");
  await expect(page.getByRole("button", { name: "Bỏ đánh dấu tài khoản", exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Đánh dấu tài khoản cần kiểm tra" })).toHaveCount(0);
});

test("account actions open dialogs and a credit retry after reload does not add Credits twice", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations", { data: { loseCreditResponse: true } });
  await signIn(context, "ADMIN");
  await page.goto("/admin/users");
  await expect(page.getByText("Online", { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Host QA" }).click();
  await expect(page).toHaveURL(new RegExp(host));
  await page.getByRole("navigation", { name: "Mục tài khoản" }).getByRole("link", { name: "Quản lý tài khoản" }).click();
  const creditButton = page.getByRole("button", { name: "Cộng Credits", exact: true });
  await creditButton.click();
  const credit = page.getByRole("dialog", { name: "Cộng Credits" });
  await expect(credit).toContainText("Host QA");
  await expect(credit.getByRole("button", { name: "Xác nhận cộng Credits" })).toBeDisabled();
  await credit.getByLabel("Số Credits cần cộng").fill("25");
  await credit.getByLabel("Lý do").fill(reason);
  await expect(credit).toContainText("125 Credits");
  await credit.getByRole("button", { name: "Hủy" }).click();
  await expect(creditButton).toBeFocused();
  expect((await (await request.get(fixture + "/__operations")).json()).data.writes).toEqual([]);
  await creditButton.click();
  await credit.getByLabel("Số Credits cần cộng").fill("25");
  await credit.getByLabel("Lý do").fill(reason);
  await credit.getByRole("button", { name: "Xác nhận cộng Credits" }).click();
  await expect(credit.getByRole("alert")).toContainText("Thử lại sẽ gửi cùng yêu cầu.");
  await page.reload();
  await creditButton.click();
  await expect(credit.getByLabel("Số Credits cần cộng")).toHaveValue("25");
  await expect(credit.getByLabel("Số Credits cần cộng")).not.toBeEditable();
  await credit.getByRole("button", { name: "Thử lại", exact: true }).click();
  await expect(page.getByRole("link", { name: "Xem giao dịch cấp Credits" })).toHaveAttribute("href", "/admin/wallet-transactions/credit-record");
  const creditOps = (await (await request.get(fixture + "/__operations")).json()).data;
  expect(creditOps.balance).toBe(125);
  expect(creditOps.writes).toHaveLength(2);
  expect(creditOps.writes[0].requestId).toMatch(/^[0-9a-f-]{36}$/);
  expect(creditOps.writes[1]).toEqual(creditOps.writes[0]);

  await page.getByRole("button", { name: "Cấp XP", exact: true }).click();
  const xp = page.getByRole("dialog", { name: "Cấp XP" });
  await xp.getByLabel("Số XP cần cộng").fill("100");
  await xp.getByLabel("Lý do").fill(reason);
  await xp.getByRole("button", { name: "Xác nhận cấp XP" }).click();
  await page.getByRole("link", { name: "Xem lần cấp XP" }).click();
  await expect(page.locator("#xp-grant-xp-record")).toContainText(reason);

  await page.getByRole("button", { name: "Khóa tài khoản", exact: true }).click();
  const moderation = page.getByRole("dialog", { name: "Khóa tài khoản" });
  await moderation.getByLabel("Lý do").fill(reason);
  await moderation.getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByRole("link", { name: "Xem lịch sử can thiệp" })).toHaveAttribute("href", "#moderation-moderation-record");
  await expect(page.locator("#moderation-moderation-record")).toContainText("Khóa tài khoản");
  await expect(page.getByRole("button", { name: "Mở khóa tài khoản" })).toBeVisible();

  await expect(page.getByRole("button", { name: "Cấp vật phẩm", exact: true })).toHaveCount(0);
  await page.getByRole("navigation", { name: "Mục tài khoản" }).getByRole("link", { name: "Kho đồ", exact: true }).click();
  await page.getByRole("button", { name: "Cấp vật phẩm", exact: true }).click();
  const inventory = page.getByRole("dialog", { name: "Cấp vật phẩm" });
  await inventory.getByLabel("Vật phẩm").selectOption({ label: "Field Scanner" });
  await inventory.getByLabel("Lý do").fill(reason);
  await inventory.getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByRole("button", { name: "Thu hồi vật phẩm", exact: true })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
});

test("user filters separate account status from game activity and keep the scope when returning", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations", { data: { userMatrix: true, locked: true } });
  await signIn(context, "ADMIN");
  await page.goto("/admin/users");
  const table = page.getByRole("table", { name: "Người dùng" });
  const player = table.getByRole("row").filter({ hasText: "Host QA" });
  await expect(player).toContainText("Đã khóa");
  await expect(player).toContainText("Online");
  await expect(player).toContainText("08/12/2026 17:00");
  await expect(player).not.toContainText("13:50");
  const guest = table.getByRole("row").filter({ hasText: "Guest QA" });
  await expect(guest.getByRole("cell").nth(3)).toContainText("0");
  await expect(guest).toContainText("Offline");
  await table.getByRole("link", { name: "Admin QA" }).click();
  await expect(page.getByRole("heading", { name: "Admin QA" })).toBeVisible();
  await expect(page.getByText("Cấp độ", { exact: true })).toHaveCount(0);
  await expect(page.getByText("Kết nối game", { exact: true })).toHaveCount(0);
  await page.getByRole("link", { name: "← Người dùng" }).click();
  await page.getByRole("button", { name: "Bộ lọc người dùng" }).click();
  const filters = page.getByRole("dialog", { name: "Lọc Người dùng" });
  await filters.getByLabel("Vai trò").selectOption("PLAYER");
  await filters.getByLabel("Trạng thái tài khoản").selectOption("LOCKED");
  await filters.getByRole("checkbox", { name: "Chỉ hiện người chơi Online" }).check();
  await filters.getByRole("button", { name: "Áp dụng" }).click();
  await expect(page.getByText("1 tài khoản phù hợp")).toBeVisible();
  await expect(table.getByRole("row")).toHaveCount(2);
  await table.getByRole("link", { name: "Host QA" }).click();
  await page.getByRole("link", { name: "← Người dùng" }).click();
  await expect(page).toHaveURL(url => url.searchParams.get("role") === "PLAYER" &&
    url.searchParams.get("status") === "LOCKED" && url.searchParams.get("onlineEstimateOnly") === "true");
  await page.getByRole("link", { name: "Xóa bộ lọc" }).click();
  await expect(page.getByText("3 tài khoản", { exact: true })).toBeVisible();
});

test("new room searches replace old room codes and invalid date boundaries stay local", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations");
  await signIn(context, "ADMIN");
  await page.goto("/admin/matches?tab=matches&roomCode=room-qa");
  const search = page.getByLabel("Mã trận hoặc mã phòng");
  await expect(search).toHaveValue("room-qa");
  await search.fill("no-such-room");
  await page.getByRole("button", { name: "Tìm kiếm" }).click();
  await expect(page).toHaveURL(/search=no-such-room/);
  expect((await (await request.get(fixture + "/__operations")).json()).data.matchFilters.roomCode).toBe("no-such-room");
  for (const filter of ["startedFrom=0001-01-01", "endedTo=9999-12-31"]) {
    await page.goto("/admin/matches?tab=matches&" + filter);
    await expect(page.getByText("Kiểm tra khoảng ngày")).toBeVisible();
  }
});

test("mobile admin keeps match filters on back and shows members before technical evidence", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations");
  await signIn(context, "ADMIN");
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/admin");
  await expect(page.getByRole("link", { name: /Phòng đang mở/ })).toHaveAttribute("href", "/admin/matches?tab=rooms&activeOnly=true");
  await expect(page.getByRole("link", { name: /Người hoạt động gần đây \(ước tính\)/ })).toHaveAttribute("href", "/admin/users?onlineEstimateOnly=true");
  await expect(page.getByText("Đi đến công việc")).toHaveCount(0);
  await page.goto("/admin/matches?tab=matches");
  await page.getByLabel("Mã trận hoặc mã phòng").fill("room-qa");
  await page.getByRole("button", { name: "Tìm kiếm" }).click();
  await page.getByRole("button", { name: "Bộ lọc trận đấu" }).click();
  const filters = page.getByRole("dialog", { name: "Lọc Trận đấu" });
  await filters.getByRole("checkbox", { name: "Phòng chờ", exact: true }).check();
  await filters.getByRole("checkbox", { name: "Cơ sở nghiên cứu", exact: true }).check();
  await filters.getByText("Lọc theo mã và ngày", { exact: true }).click();
  await filters.getByRole("button", { name: "Mở lịch · Bắt đầu từ ngày" }).click();
  const calendar = filters.getByRole("dialog", { name: "Chọn ngày · Bắt đầu từ ngày" });
  await calendar.getByLabel("Năm", { exact: true }).selectOption("2026");
  await calendar.getByLabel("Tháng", { exact: true }).selectOption("12");
  await calendar.getByRole("button", { name: "08/12/2026" }).click();
  await filters.getByRole("button", { name: "Áp dụng bộ lọc" }).click();
  await expect(page.getByText(/Bắt đầu từ ngày 08\/12\/2026/)).toBeVisible();
  await page.getByRole("link", { name: "Trang sau" }).click();
  await expect(page).toHaveURL(url => url.searchParams.get("page") === "2");
  const query = new URL(page.url()).searchParams;
  expect(query.get("search")).toBe("room-qa");
  expect(query.get("statuses")).toBe("Lobby");
  expect(query.get("maps")).toBe("SciFi");
  expect(query.get("page")).toBe("2");
  await page.getByRole("link", { name: "room-qa", exact: true }).click();
  const members = page.getByRole("heading", { name: "Người chơi trong trận" });
  await expect(members).toBeVisible();
  const [memberPosition, technicalPosition] = await Promise.all([members.boundingBox(),
    page.getByText("Chi tiết kỹ thuật", { exact: true }).boundingBox()]);
  expect(memberPosition!.y).toBeLessThan(technicalPosition!.y);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  const mobileMenu = page.locator(".admin-mobile-nav > summary");
  await mobileMenu.focus();
  await page.keyboard.press("Enter");
  const menu = page.getByRole("navigation", { name: "Điều hướng quản trị di động" });
  await expect(menu.getByRole("link", { name: "Phòng và trận đấu" })).toHaveAttribute("aria-current", "page");
  await expect(menu.getByRole("link", { name: "Cấu hình trận" })).toBeVisible();
  await menu.getByRole("link", { name: "Phòng và trận đấu" }).focus();
  await page.keyboard.press("Escape");
  await expect(mobileMenu).toBeFocused();
  await expect(menu).toBeHidden();
  await page.setViewportSize({ width: 1440, height: 900 });
  const desktopMenu = page.getByRole("navigation", { name: "Điều hướng quản trị", exact: true });
  await expect(desktopMenu.getByRole("link", { name: "Phòng và trận đấu" })).toHaveAttribute("aria-current", "page");
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(1440);
  await page.getByRole("link", { name: "← Phòng và trận đấu" }).click();
  await expect(page).toHaveURL(url => url.pathname === "/admin/matches" && url.searchParams.get("page") === "2");
  await expect(page.getByText(/Bắt đầu từ ngày 08\/12\/2026/)).toBeVisible();
  expect(new URL(page.url()).searchParams.get("page")).toBe("2");
  await page.getByRole("link", { name: "Xóa bộ lọc" }).click();
  await expect(page.getByText("Đang lọc")).toHaveCount(0);
});

test("player details keep account data first and open shareable tabs on mobile", async ({ page, context, request }) => {
  await request.post(fixture + "/__operations");
  await signIn(context, "ADMIN");
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/admin/users?onlineEstimateOnly=true&search=qa");
  await page.getByRole("link", { name: "Host QA" }).click();
  await expect(page.getByText("Cấp độ", { exact: true })).toBeVisible();
  await expect(page.getByText("3", { exact: true })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Hồ sơ AI và lịch sử điểm" })).toHaveCount(0);
  const tabs = page.getByRole("navigation", { name: "Mục tài khoản" });
  await tabs.getByRole("link", { name: "Hồ sơ AI" }).click();
  await expect(page.getByRole("heading", { name: "Hồ sơ AI và lịch sử điểm" })).toBeVisible();
  await page.reload();
  await expect(tabs.getByRole("link", { name: "Hồ sơ AI" })).toHaveAttribute("aria-current", "page");
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  await tabs.getByRole("link", { name: "Giao dịch" }).click();
  await expect(page.getByRole("heading", { name: "Giao dịch và lịch sử" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Xem trận của người chơi" })).toHaveAttribute(
    "href", "/admin/matches?tab=matches&userId=" + host);
  await page.getByRole("link", { name: "← Người dùng" }).click();
  await expect(page).toHaveURL(url => url.pathname === "/admin/users" && url.searchParams.get("search") === "qa");
  await page.getByRole("button", { name: "Bộ lọc người dùng" }).click();
  await expect(page.getByRole("checkbox", { name: "Chỉ hiện người chơi Online" })).toBeChecked();
});
