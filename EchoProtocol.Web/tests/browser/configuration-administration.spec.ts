import { fillVietnamTime } from "./support/vietnam-time";
import { expect, test } from "@playwright/test";

test.beforeEach(async ({ context }) => {
  const payload = Buffer.from(JSON.stringify({ sub: "commerce-admin-fixture", unique_name: "Admin",
    role: "ADMIN", exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: `fixture.${payload}.fixture`, url: "http://127.0.0.1:3421" }]);
});

test("configuration tabs preserve links and distinguish active Web versions from compatible sources", async ({ page, request }) => {
  await request.post("http://127.0.0.1:3422/__configuration");
  await page.goto("/admin/remote-fixed");
  const tabs = page.getByRole("navigation", { name: "Mục cấu hình trận" });
  const current = page.getByRole("table", { name: "Cấu hình hiện hành" });
  await expect(tabs.getByRole("link", { name: "Cấu hình hiện hành" })).toHaveAttribute("aria-current", "page");
  for (const version of ["fixture-expedition", "fixture-purge"]) {
    await expect(current.getByRole("row").filter({ hasText: version })).toContainText("Cần đối chiếu phiên bản");
  }
  await expect(current.getByRole("row").filter({ hasText: "fixture-salvage" })).toContainText("Dùng cấu hình Web");
  await expect(page.getByText("Giao thức cấu hình · RFB-1")).toBeHidden();
  await expect(current.getByRole("link", { name: "Có thể điều chỉnh độ khó tự động" })).toHaveCount(1);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

  await page.getByLabel("Bản đồ và chế độ").selectOption("SciFi");
  await page.getByRole("combobox", { name: "Phiên bản game", exact: true }).selectOption("0.1.2");
  await page.getByRole("button", { name: "Lọc cấu hình" }).click();
  const expedition = current.getByRole("row").filter({ hasText: "fixture-expedition" });
  await expect(expedition).toContainText("Mặc định trong game");
  await expect(expedition).toContainText("Bản Web dành cho phiên bản 0.1.1.");
  await page.getByRole("combobox", { name: "Phiên bản game", exact: true }).selectOption("0.1.1");
  await page.getByRole("button", { name: "Lọc cấu hình" }).click();
  await expect(expedition).toContainText("Dùng cấu hình Web");
  await expect(expedition).toContainText("Game chưa hỗ trợ tùy chỉnh từ Web sẽ dùng mặc định.");
  await tabs.getByRole("link", { name: "Phiên bản cấu hình" }).click();
  const versions = page.getByRole("table", { name: "Phiên bản cấu hình" });
  await expect(page).toHaveURL(/tab=versions.*mapId=SciFi/);
  await expect(current).toHaveCount(0);
  await expect(versions.getByText("fixture-archived")).toHaveCount(0);
  await page.getByRole("checkbox", { name: "Hiện bản đã ẩn" }).check();
  await page.getByRole("button", { name: "Lọc cấu hình" }).click();
  await expect(versions.getByRole("row").filter({ hasText: "fixture-archived" })).toContainText("Đã ẩn");
  const generated = versions.getByRole("link", { name: "Bản cập nhật · 10/12/2026 10:30" });
  await generated.click();
  const generatedCode = page.getByText("Mã cấu hình · cfg-20261210033000-1234567890abcdef1234567890abcdef");
  await expect(generatedCode).toBeHidden();
  await page.getByText("Chi tiết kỹ thuật", { exact: true }).click();
  await expect(generatedCode).toBeVisible();
  await page.goBack();
  await versions.getByRole("link", { name: "fixture-expedition" }).click();
  await expect(page.getByRole("heading", { name: "fixture-expedition", exact: true })).toBeVisible();
  await page.goBack();
  await expect(versions.getByText("fixture-archived")).toBeVisible();
  await page.reload();
  await expect(tabs.getByRole("link", { name: "Phiên bản cấu hình" })).toHaveAttribute("aria-current", "page");

  await page.goto("/admin/remote-fixed/salvage?version=fixture-draft");
  await expect(tabs.getByRole("link", { name: "Phiên bản cấu hình" })).toHaveAttribute("aria-current", "page");
  await expect(versions.getByRole("row").filter({ hasText: "fixture-salvage" })).toContainText("Đang kích hoạt");
  await expect(page.getByRole("heading", { name: "Thông số fixture-draft" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Sửa bản nháp" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Sao chép thành bản mới" })).toBeVisible();
  await expect(page.getByRole("spinbutton")).toHaveCount(0);
  await page.getByRole("link", { name: "Sửa bản nháp" }).click();
  await expect(page.getByRole("heading", { name: "Sửa bản nháp" })).toBeVisible();
  await expect(page.getByLabel("Mã cấu hình")).toHaveValue("fixture-draft");
  await expect(page.getByRole("combobox", { name: "Độ khó" })).toHaveCount(0);
  await page.goto("/admin/remote-fixed?create=1&mapId=Scene_B");
  await expect(page.getByRole("heading", { name: "Tạo cấu hình trận" })).toBeVisible();
  const createMap = page.getByRole("combobox", { name: "Bản đồ", exact: true });
  await expect(createMap.locator("option:checked")).toHaveText(/Thanh trừng/);
  await createMap.selectOption("Salvage_SciFi");
  await expect(page).toHaveURL(/create=1&mapId=Scene_B/);
  await expect(page.getByRole("button", { name: "Lưu bản nháp" })).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Phiên bản game tương thích" })).toHaveCount(0);
});

test("a difficulty filter excludes Salvage unless its own map is selected", async ({ page, request }) => {
  await request.post("http://127.0.0.1:3422/__configuration");
  await page.goto("/admin/remote-fixed?difficulty=HARD");
  const table = page.getByRole("table", { name: "Cấu hình hiện hành" });
  await expect(table.getByRole("row")).toHaveCount(4);
  await expect(table.getByText("Theo chuyến")).toHaveCount(0);
  await page.getByLabel("Bản đồ và chế độ").selectOption("Salvage_SciFi");
  await page.getByRole("button", { name: "Lọc cấu hình" }).click();
  await expect(table.getByText("Theo chuyến")).toBeVisible();
  await expect(table.getByText("fixture-salvage")).toBeVisible();
});

test("default confirmation requires a reason and changes only the selected scope", async ({ page, request }) => {
  const fixture = "http://127.0.0.1:3422/__configuration";
  await request.post(fixture, { data: { webOff: true } });
  await page.goto("/admin/remote-fixed");
  const table = page.getByRole("table", { name: "Cấu hình hiện hành" });
  const expedition = table.getByRole("row").filter({ hasText: "fixture-expedition" });
  await expect(expedition).toContainText("Nguồn Web đang tắt.");
  await expect(table.getByRole("row").filter({ hasText: "fixture-salvage" })).toContainText("Dùng cấu hình Web");
  await request.post(fixture);
  await page.reload();
  await expedition.locator("summary").click();
  const trigger = expedition.getByRole("button", { name: "Dùng mặc định" });
  await trigger.click();
  const dialog = page.getByRole("dialog", { name: "Dùng mặc định" });
  await expect(dialog).toContainText("Cơ sở nghiên cứu · Khám phá · Thường · Phiên bản 0.1.1");
  await expect(dialog).toContainText("fixture-expedition");
  await expect(dialog).toContainText("Mặc định trong game");
  const confirm = dialog.getByRole("button", { name: "Xác nhận" });
  await expect(confirm).toBeDisabled();
  await dialog.getByLabel("Lý do thay đổi").fill("   ");
  await expect(confirm).toBeDisabled();
  await dialog.getByLabel("Lý do thay đổi").fill("Hủy kiểm tra");
  await dialog.getByRole("button", { name: "Hủy" }).click();
  await expect(dialog).toBeHidden();
  await expect(trigger).toBeFocused();
  expect((await (await request.get(fixture)).json()).data).toEqual([]);

  await trigger.click();
  await expect(dialog.getByLabel("Lý do thay đổi")).toHaveValue("");
  await dialog.getByLabel("Lý do thay đổi").fill("Dùng lại cân bằng trong game");
  await confirm.click();
  await expect(dialog).toBeHidden();
  await expect(table.getByText("fixture-expedition")).toHaveCount(0);
  await expect(table.getByText("fixture-purge")).toBeVisible();
  await expect(table.getByText("fixture-salvage")).toBeVisible();
  expect((await (await request.get(fixture)).json()).data).toEqual([
    { version: "fixture-expedition", reason: "Dùng lại cân bằng trong game" },
  ]);
  await page.goto("/admin/remote-fixed?tab=versions&mapId=SciFi");
  await expect(page.getByRole("row").filter({ hasText: "fixture-expedition" })).toContainText("Ngừng áp dụng");

  await page.goto("/admin/remote-fixed?mapId=Scene_B");
  await table.getByRole("row").filter({ hasText: "fixture-purge" }).locator("summary").click();
  await page.getByRole("button", { name: "Dùng mặc định" }).click();
  await expect(dialog).toContainText("Thanh trừng · Thường");
  await dialog.getByLabel("Lý do thay đổi").fill("Dùng lại luật Thanh trừng");
  await confirm.click();
  await expect(table.getByText("fixture-purge")).toHaveCount(0);

  await request.post(fixture);
  await page.goto("/admin/remote-fixed?mapId=Salvage_SciFi");
  await page.locator("tbody summary").click();
  await page.getByRole("button", { name: "Dùng mặc định" }).click();
  await expect(dialog).toContainText("Chuyến Thu hồi đã lưu giữ cấu hình cũ.");
  await dialog.getByLabel("Lý do thay đổi").fill("Dùng lại luật Thu hồi");
  await confirm.click();
  await expect(table.getByText("fixture-salvage")).toHaveCount(0);
  await expect(table).toContainText("Mặc định trong game");
  await request.post(fixture);
});

test("economy tabs, price modal cancellation, and scoped analytics", async ({ page, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce");
  await page.goto("/admin/economy?tab=items");
  const tabs = page.getByRole("navigation", { name: "Mục kinh tế" });
  await expect(tabs.getByRole("link", { name: "Giá và lịch bán" })).toHaveAttribute("aria-current", "page");
  await expect(page.getByLabel("Giá mới (Credits)")).toHaveCount(0);
  const edit = page.getByRole("table", { name: "Giá vật phẩm" }).getByRole("row", { name: /Field Scanner/ })
    .getByRole("button", { name: "Chỉnh sửa" });
  const itemPrices = page.getByRole("table", { name: "Giá vật phẩm" });
  for (const title of ["Có quyền dùng", "Đang trang bị", "Tỷ lệ trang bị"])
    await expect(itemPrices.getByRole("columnheader", { name: title, exact: true })).toBeVisible();
  const scannerRow = itemPrices.getByRole("row", { name: /Field Scanner/ });
  await expect(scannerRow.getByRole("cell", { name: "3", exact: true })).toBeVisible();
  await expect(scannerRow.getByRole("cell", { name: "2", exact: true })).toBeVisible();
  await expect(scannerRow.getByRole("cell", { name: "66,7%", exact: true })).toBeVisible();
  const unownedRow = itemPrices.getByRole("row", { name: /Limited Coat/ });
  await expect(unownedRow.getByRole("cell", { name: "0", exact: true })).toHaveCount(2);
  await expect(unownedRow.getByRole("cell", { name: "—", exact: true })).toBeVisible();
  await page.getByRole("combobox", { name: "Danh mục", exact: true }).selectOption("TEAM_TOOL");
  await expect(itemPrices.getByText("Limited Coat")).toHaveCount(0);
  await expect(scannerRow.getByRole("cell", { name: "66,7%", exact: true })).toBeVisible();
  await edit.click();
  const dialog = page.getByRole("dialog", { name: /Chỉnh sửa · Field Scanner/ });
  await dialog.getByLabel("Giá mới (Credits)").fill("37");
  await expect(dialog.getByText(/Sau khi lưu · 37 Credits/)).toBeVisible();
  const bounds = await dialog.boundingBox();
  expect(bounds!.x).toBeGreaterThanOrEqual(0);
  expect(bounds!.width + bounds!.x).toBeLessThanOrEqual(page.viewportSize()!.width);
  await page.keyboard.press("Escape");
  await expect(dialog).toBeHidden();
  await expect(edit).toBeFocused();
  await edit.click();
  await expect(dialog.getByLabel("Giá mới (Credits)")).toHaveValue("");
  await dialog.getByRole("button", { name: "Hủy" }).click();
  await tabs.getByRole("link", { name: "Lịch sử" }).click();
  await expect(page).toHaveURL(/tab=history$/);
  await expect(page.getByRole("heading", { name: "Lịch sử thay đổi" })).toBeVisible();

  await tabs.getByRole("link", { name: "Phân tích" }).click();
  await expect(tabs.getByRole("link", { name: "Phân tích" })).toHaveAttribute("aria-current", "page");
  const finance = page.getByRole("region", { name: "Nạp và chi tiêu · 30 ngày" });
  await expect(finance.getByText("Tiền nạp đã xác nhận").locator("..")).toContainText(/50[. ]000/);
  await expect(finance.getByText("Credits đã cộng từ nạp").locator("..")).toContainText("500");
  await expect(finance.getByText("Credits đã chi mua vật phẩm").locator("..")).toContainText("100");
  const rewardAudit = page.getByRole("heading", { name: "Phần thưởng trận đấu" }).locator("../..");
  for (const [label, count] of [["Đủ biên nhận", "4"], ["Chờ xử lý thưởng", "1"], ["Đã xử lý, thiếu biên nhận", "1"]])
    await expect(rewardAudit.getByText(label, { exact: true }).locator("..").locator("dd")).toHaveText(count);
  await expect(rewardAudit.getByText("XP trung bình mỗi lượt", { exact: true }).locator("..").locator("dd"))
    .toHaveText(["50", "4 lượt có ghi XP"]);
  const missingReceipts = rewardAudit.getByRole("table", { name: "Trận thiếu biên nhận thưởng" });
  await expect(missingReceipts).toBeHidden();
  await rewardAudit.getByText("Trận cần đối soát", { exact: true }).click();
  await expect(missingReceipts.getByRole("cell", { name: "1 / 2", exact: true })).toBeVisible();
  await expect(missingReceipts.getByRole("link", { name: "Xem trận" })).toHaveAttribute(
    "href", "/admin/matches/14000000-0000-0000-0000-000000000002");
  const rewards = rewardAudit.getByRole("group", { name: "Credits thưởng theo nhóm trận" });
  await rewards.getByRole("combobox").selectOption({ label: "XP TB mỗi lượt" });
  await expect(rewards.locator("strong")).toHaveText(["20", "80", "—"]);
  await rewards.getByRole("button", { name: "Bảng số liệu" }).click();
  const rewardsByMatch = rewardAudit.getByRole("table", { name: "Credits thưởng theo nhóm trận" });
  const purgeRewards = rewardsByMatch.getByRole("row", { name: /Thanh trừng/ });
  for (const value of ["Vùng ngập · Săn alien", "Thanh trừng", "Khó", "2", "50", "80"])
    await expect(purgeRewards.getByRole("cell", { name: value, exact: true })).toBeVisible();
  await expect(rewardsByMatch.getByRole("row", { name: /Thu hồi/ }).getByRole("cell", { name: "—", exact: true })).toBeVisible();
  const experience = page.getByRole("heading", { name: "Tiến trình người chơi" }).locator("../..");
  await expect(experience.getByText("Tổng XP từ trận", { exact: true }).locator("..").locator("dd")).toHaveText("12.345 XP");
  await expect(experience.getByText("Tổng XP do admin cấp", { exact: true }).locator("..").locator("dd")).toHaveText("456 XP");
  const wallet = page.getByRole("heading", { name: "Hoạt động ví · 30 ngày" }).locator("..");
  await expect(wallet.getByText("XP quản trị cấp", { exact: true })).toHaveCount(0);
  for (const name of ["Người chơi đạt mốc cấp", "Ngoại trang tiến trình đã nhận"]) {
    const chart = page.getByRole("group", { name, exact: true });
    await expect(chart.getByRole("figure")).toBeVisible();
    await chart.getByRole("button", { name: "Bảng số liệu" }).click();
  }
  const flows = wallet.getByRole("group", { name: "Nguồn biến động số dư" });
  await expect(flows.locator("strong")).toHaveText(["+120", "-60"]);
  const bars = flows.locator("li > div[aria-hidden] > div");
  const barBounds = await bars.evaluateAll(items => items.map(el => el.getBoundingClientRect().toJSON()));
  expect(barBounds[0].width).toBeCloseTo(barBounds[1].width * 2, 0);
  expect(barBounds[0].left).toBeCloseTo(barBounds[1].right, 0);
  await flows.getByRole("button", { name: "Bảng số liệu" }).click();
  await expect(flows.getByRole("table")).toContainText("-60");
  const milestones = page.getByRole("table", { name: "Người chơi đạt mốc cấp" });
  const levelThree = milestones.getByRole("row").filter({ hasText: "Cấp 3" });
  await expect(levelThree.locator(".portal-record-value")).toHaveText(["Cấp 3", "2", "1", "2"]);
  const cosmetics = page.getByRole("table", { name: "Ngoại trang tiến trình đã nhận" });
  await expect(cosmetics.getByRole("row").filter({ hasText: "Dấu ấn thám hiểm" }).locator(".portal-record-value"))
    .toHaveText(["Dấu ấn thám hiểm", "1", "2"]);
  const technical = page.getByText("Chi tiết kỹ thuật", { exact: true });
  const distribution = page.getByText("Phân vị 90 của số dư mẫu", { exact: false });
  await expect(distribution).toBeHidden();
  await technical.focus();
  await page.keyboard.press("Enter");
  await expect(distribution).toBeVisible();
  const cohorts = page.getByRole("table", { name: "Dữ liệu phần thưởng theo nhóm trận" });
  await expect(cohorts).toBeHidden();
  await page.getByText("Cân bằng phần thưởng", { exact: true }).click();
  const cohortChart = page.getByRole("group", { name: "Dữ liệu phần thưởng theo nhóm trận" });
  await cohortChart.getByRole("combobox").selectOption({ label: "Thời gian thắng trung vị (phút)" });
  await expect(cohortChart.locator("strong")).toHaveText(["—", "18"]);
  await cohortChart.getByRole("button", { name: "Bảng số liệu" }).click();
  const v3 = cohorts.getByRole("row").filter({ hasText: "Thưởng theo đóng góp, bản đồ và độ khó" });
  await expect(v3.getByRole("cell", { name: "—", exact: true })).toHaveCount(2);
  await page.getByRole("combobox", { name: "Cách tính thưởng" }).selectOption("SALVAGE_DAILY_V2");
  await expect(v3).toHaveCount(0);
  await expect(cohorts.getByText("Thu hồi · Theo ngày")).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  await tabs.getByRole("link", { name: "Quy tắc thưởng" }).click();
  await expect(tabs.getByRole("link", { name: "Quy tắc thưởng" })).toHaveAttribute("aria-current", "page");
});

test("economy deep links keep the admin authorization boundary", async ({ page, context }) => {
  const url = "http://127.0.0.1:3421";
  const claims = { sub: "portal-fixture", unique_name: "Player", role: "PLAYER", exp: Math.floor(Date.now() / 1000) + 3600 };
  const value = "fixture." + Buffer.from(JSON.stringify(claims)).toString("base64url") + ".fixture";
  await context.addCookies([{ name: "echo_session", value, url }]);
  await page.goto("/admin/economy?tab=history");
  await expect(page).toHaveURL(/\/dashboard$/);
  await expect(page.getByRole("heading", { name: "Lịch sử thay đổi" })).toHaveCount(0);
  await page.goto("/admin/finance?days=7&lang=en");
  await expect(page).toHaveURL(/\/dashboard$/);
  await expect(page.getByRole("heading", { name: "Economy and Shop" })).toHaveCount(0);
});

test("reward editor keeps fixed V3 fields and applies only confirmed valid changes", async ({ page, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce");
  await page.goto("/admin/economy");
  await expect(page.getByText("Cấu hình mặc định", { exact: true })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);
  const save = page.getByRole("button", { name: "Lưu mức thưởng" });
  const changePolicy = page.getByRole("button", { name: "Đổi cách tính thưởng", exact: true });
  const policyPicker = page.getByRole("dialog", { name: "Đổi cách tính thưởng" });
  const caps = page.getByRole("region", { name: "Mức thưởng tối đa" });
  const mapFactors = page.getByText("Hệ số bản đồ và độ khó", { exact: true });
  await expect(caps).toContainText("320 Credits");
  await expect(caps).toContainText("368 Credits");
  await expect(save).toBeDisabled();
  await expect(page.getByRole("table", { name: "Các khoản thưởng" }).getByRole("spinbutton")).toHaveCount(0);
  if (process.env.ECHO_REWARD_SCREENSHOTS)
    await page.screenshot({ path: process.env.ECHO_REWARD_SCREENSHOTS + "/rewards-" + test.info().project.name + ".png", fullPage: true });
  await expect(page.getByText("Thưởng cơ bản", { exact: true })).toHaveCount(0);
  await changePolicy.focus();
  await page.keyboard.press("Enter");
  await expect(policyPicker.getByText("Thưởng theo đóng góp, bản đồ và độ khó", { exact: true })).toBeVisible();
  await expect(policyPicker.getByRole("button", { name: "Thưởng theo đóng góp", exact: true })).toBeVisible();
  if (process.env.ECHO_REWARD_SCREENSHOTS)
    await page.screenshot({ path: process.env.ECHO_REWARD_SCREENSHOTS + "/reward-picker-" + test.info().project.name + ".png" });
  await policyPicker.getByRole("button", { name: "Thưởng cơ bản", exact: true }).click();
  await expect(policyPicker.getByRole("columnheader", { name: "XP", exact: true })).toHaveCount(0);
  await expect(policyPicker.getByText(/tối đa 225 XP/)).toBeVisible();
  await expect(policyPicker.getByLabel("Trần Credits mỗi trận")).toHaveAttribute("min", "0");
  await page.keyboard.press("Escape");
  await expect(policyPicker).toHaveCount(0);
  await expect(changePolicy).toBeFocused();
  await mapFactors.click();
  await page.getByLabel("Vùng ngập (phút)", { exact: true }).fill("30");
  await expect(caps).toContainText("552 Credits");
  await page.getByRole("button", { name: "Hủy thay đổi" }).click();
  await expect(caps).toContainText("368 Credits");
  await mapFactors.click();
  await changePolicy.click();
  await policyPicker.getByRole("button", { name: "Thưởng theo đóng góp", exact: true }).click();
  await expect(policyPicker.getByLabel("Thắng trận (XP)")).toBeEditable();
  await expect(policyPicker.getByLabel("Trần Credits mỗi trận")).toHaveAttribute("min", "1");
  await policyPicker.getByText("Điều kiện đóng góp", { exact: true }).click();
  await policyPicker.getByLabel("Đội có 1 hành động (%)", { exact: true }).fill("90");
  await policyPicker.getByRole("button", { name: "Lưu mức thưởng" }).click();
  await expect(policyPicker.getByRole("status")).toContainText("Hệ số đội phải tăng dần");
  await policyPicker.getByRole("button", { name: "Hủy thay đổi" }).click();
  await expect(save).toBeDisabled();
  const loss = page.getByLabel("Credits tối đa/phút", { exact: true });
  await loss.fill("5");
  await expect(page.getByText("1 thay đổi chưa lưu")).toBeVisible();
  await save.click();
  await page.getByRole("dialog", { name: "Áp dụng mức thưởng", exact: true }).getByRole("button", { name: "Hủy", exact: true }).click();
  await expect(page.getByText("Cấu hình mặc định", { exact: true })).toBeVisible();
  await save.click();
  await page.getByRole("dialog", { name: "Áp dụng mức thưởng", exact: true }).getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByText("Đã áp dụng cấu hình thưởng.")).toBeVisible();
  await page.reload();
  await expect(loss).toHaveValue("5");
  await expect(page.getByText(/Hiệu lực từ 09\/12\/2026 13:30/)).toBeVisible();
  await expect(save).toBeDisabled();

  await changePolicy.click();
  await policyPicker.getByRole("button", { name: "Thưởng theo đóng góp", exact: true }).click();
  await policyPicker.getByRole("button", { name: "Lưu mức thưởng" }).click();
  const confirmation = page.getByRole("dialog", { name: "Áp dụng mức thưởng", exact: true });
  await confirmation.getByRole("button", { name: "Hủy", exact: true }).click();
  await expect(policyPicker).toBeVisible();
  await policyPicker.getByRole("button", { name: "Lưu mức thưởng" }).click();
  const sent = page.waitForRequest(req => req.method() === "POST" && req.url().endsWith("/api/bff/admin/economy/rewards"));
  await confirmation.getByRole("button", { name: "Xác nhận", exact: true }).click();
  expect((await sent).postDataJSON()).toMatchObject({ policyKey: "REWARD_V2", maximum: 320, winExperience: 75 });
  await expect(policyPicker).toHaveCount(0);
  await expect(page.getByRole("heading", { name: "Đang áp dụng · Thưởng theo đóng góp", exact: true })).toBeVisible();
  await page.reload();
  await expect(page.getByRole("heading", { name: "Đang áp dụng · Thưởng theo đóng góp", exact: true })).toBeVisible();
});

test("reward draft survives tab changes and saves twice without reloading", async ({ page, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce");
  await page.goto("/admin/economy");
  const loss = page.getByLabel("Credits tối đa/phút", { exact: true });
  const reason = page.getByLabel("Lý do thay đổi (không bắt buộc)");
  const save = page.getByRole("button", { name: "Lưu mức thưởng" });
  await loss.fill("5");
  await reason.fill("Giữ bản nháp khi đổi tab");
  await page.getByRole("link", { name: "Lịch sử", exact: true }).click();
  await expect(page).toHaveURL(/tab=history$/);
  await expect(loss).toBeHidden();
  await page.getByRole("link", { name: "Quy tắc thưởng", exact: true }).click();
  await expect(loss).toHaveValue("5");
  await expect(reason).toHaveValue("Giữ bản nháp khi đổi tab");

  await page.getByRole("button", { name: "Đổi cách tính thưởng", exact: true }).click();
  const policyPicker = page.getByRole("dialog", { name: "Đổi cách tính thưởng" });
  await policyPicker.getByRole("button", { name: "Thưởng theo đóng góp", exact: true }).click();
  await policyPicker.getByLabel("Thắng trận (XP)", { exact: true }).fill("100");
  await policyPicker.getByRole("button", { name: "Hủy thay đổi", exact: true }).click();
  await expect(policyPicker).toHaveCount(0);
  await expect(page.getByRole("heading", { name: "Đang áp dụng · Thưởng theo đóng góp, bản đồ và độ khó", exact: true })).toBeVisible();
  await expect(loss).toHaveValue("5");
  await expect(reason).toHaveValue("Giữ bản nháp khi đổi tab");

  await save.click();
  await page.getByRole("dialog", { name: "Áp dụng mức thưởng", exact: true }).getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByText("Đã áp dụng cấu hình thưởng.")).toBeVisible();
  await loss.fill("6");
  await save.click();
  await page.getByRole("dialog", { name: "Áp dụng mức thưởng", exact: true }).getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByText("Đã áp dụng cấu hình thưởng.")).toBeVisible();
  await page.getByRole("link", { name: "Lịch sử", exact: true }).click();
  const history = page.getByRole("table", { name: "Lịch sử quy tắc thưởng và đợt bán" });
  await expect(history).toContainText("4 → 5");
  await expect(history).toContainText("5 → 6");
});

test("economy price keeps zero and blank explicit, and history keeps review and pagination", async ({ page, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce", { data: { history: true } });
  await page.goto("/admin/economy?tab=history");
  const history = page.getByRole("table", { name: "Lịch sử thay đổi" });
  await expect(history.getByText("Quản trị QA").first()).toBeVisible();
  await page.getByRole("button", { name: "Trang sau" }).click();
  await expect(history.getByRole("row")).toHaveCount(2);
  const filter = history.getByRole("button", { name: "Lọc Trạng thái" });
  if (await filter.isVisible()) await filter.click();
  await page.getByRole("combobox", { name: "Trạng thái", exact: true }).selectOption("PENDING");
  if (await filter.isVisible()) await page.keyboard.press("Escape");
  await expect(history.getByRole("row")).toHaveCount(2);
  await history.getByRole("button", { name: "Xem chi tiết" }).click();
  const review = page.getByRole("dialog", { name: /Field Scanner/ });
  await expect(review.getByText("Kiểm tra lịch sử đề xuất cũ", { exact: false })).toBeVisible();
  await review.getByLabel("Lý do xử lý").fill("Từ chối thử nghiệm đề xuất cũ");
  await review.getByRole("button", { name: "Từ chối" }).click();
  await page.getByRole("dialog", { name: "Từ chối đề xuất", exact: true }).getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByText("Đã ghi nhận quyết định.")).toBeVisible();

  await page.getByRole("link", { name: "Giá và lịch bán" }).click();
  const priceTable = page.getByRole("table", { name: "Giá vật phẩm" });
  await priceTable.getByRole("row", { name: /Field Scanner/ }).getByRole("button", { name: "Chỉnh sửa" }).click();
  const edit = page.getByRole("dialog", { name: /Field Scanner/ });
  await edit.getByLabel("Giá mới (Credits)").fill("0");
  await expect(edit.getByLabel("Cấp mua mới")).toHaveValue("");
  await edit.getByLabel("Lý do thay đổi").fill("Điều chỉnh giá để kiểm thử");
  await edit.getByRole("button", { name: "Lưu thay đổi" }).click();
  await page.getByRole("dialog", { name: "Áp dụng giá và cấp mua", exact: true }).getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(priceTable.getByRole("row", { name: /Field Scanner/ }).getByRole("cell", { name: "0", exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Lịch sử", exact: true }).click();
  await expect(history.getByText("30 → 0 Credits")).toBeVisible();
});

test("economy history displays reward and sale snapshots, actors, Vietnam time and reasons", async ({ page, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce");
  await page.goto("/admin/economy");
  await page.getByLabel("Credits tối đa/phút", { exact: true }).fill("5");
  await page.getByLabel("Lý do thay đổi (không bắt buộc)").fill("Sửa trần khi thua");
  await page.getByRole("button", { name: "Lưu mức thưởng" }).click();
  await page.getByRole("dialog", { name: "Áp dụng mức thưởng", exact: true }).getByRole("button", { name: "Xác nhận", exact: true }).click();
  await expect(page.getByText("Đã áp dụng cấu hình thưởng.")).toBeVisible();

  await page.getByRole("link", { name: "Giá và lịch bán" }).click();
  await page.getByRole("button", { name: "Tạo đợt bán", exact: true }).click();
  const create = page.getByRole("form", { name: "Tạo đợt bán giới hạn" });
  await create.getByRole("combobox", { name: "Mặt hàng", exact: true }).selectOption({ label: "Limited Coat" });
  await create.getByLabel("Tổng suất").fill("2");
  await fillVietnamTime(create, "Bắt đầu (giờ Việt Nam)", "2026-12-20T18:00");
  await fillVietnamTime(create, "Kết thúc (giờ Việt Nam)", "2026-12-20T21:00");
  await create.getByLabel("Lý do (không bắt buộc)").fill("Mở bán cuối tuần");
  await create.getByRole("button", { name: "Tạo đợt bán", exact: true }).click();
  await expect(page.getByText(/Đã lưu đợt bán/)).toBeVisible();
  await page.getByRole("table", { name: "Đợt bán giới hạn" }).getByRole("button", { name: "Kết thúc sớm" }).click();
  const end = page.getByRole("dialog", { name: /Kết thúc sớm/ });
  await end.getByLabel("Sau khi kết thúc").selectOption("regular");
  await end.getByLabel("Lý do (không bắt buộc)").fill("Đổi lịch sự kiện");
  await end.getByRole("button", { name: "Xác nhận kết thúc" }).click();
  await expect(page.getByText("Đã kết thúc đợt bán.")).toBeVisible();

  await page.getByRole("link", { name: "Lịch sử", exact: true }).click();
  const history = page.getByRole("table", { name: "Lịch sử quy tắc thưởng và đợt bán" });
  await expect(history.getByRole("row")).toHaveCount(4);
  await expect(history.getByRole("row").filter({ hasText: "Cập nhật quy tắc thưởng" })).toContainText("4 → 5");
  await expect(history.getByRole("row").filter({ hasText: "Tạo đợt bán" })).toContainText("Mở bán cuối tuần");
  await expect(history.getByRole("row").filter({ hasText: "Kết thúc sớm" })).toContainText("Đóng bán → Trở lại bán thường");
  await expect(history).toContainText("Quản trị QA");
  await expect(history).toContainText("09/12/2026 13:30");
  await expect(history).toContainText("Sửa trần khi thua");
  await expect(history).toContainText("Đổi lịch sự kiện");
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

  await page.getByRole("combobox", { name: "Thao tác", exact: true }).selectOption("REWARD_SAVE");
  await page.getByRole("button", { name: "Lọc lịch sử" }).click();
  await expect(page).toHaveURL(/historyAction=REWARD_SAVE/);
  await expect(history.getByRole("row")).toHaveCount(2);
});

test("Adaptive opens the requested section and requires a fresh preview after edits", async ({ page }) => {
  await page.route("**/api/bff/admin/adaptive/preview", route => route.fulfill({ json: { success: true, data: {
    selected: { id: "fixed", version: "1" }, usedFixedFallback: true, previewFingerprint: "qa-preview",
  } } }));
  await page.goto("/admin/adaptive");
  await expect(page.getByText("Cơ sở nghiên cứu · Khám phá · Thường · Bản game 0.1.1")).toBeVisible();
  const before = page.getByRole("checkbox", { name: "Bật điều chỉnh trước trận" });
  await expect(before).toBeHidden();
  const nav = page.getByRole("navigation", { name: "Mục điều chỉnh độ khó" });
  await nav.getByRole("link", { name: "Trước trận" }).click();
  await expect(before).toBeVisible();
  const fallback = page.getByRole("combobox", { name: "Cấu hình dự phòng", exact: true });
  await expect(fallback).toHaveValue(JSON.stringify(["fixed", "1"]));
  await expect(fallback.locator("option:checked")).toHaveText("Dự phòng mặc định · 7,5 m/s · 5 suất hỗ trợ");

  await nav.getByRole("link", { name: "Giữa trận" }).click();
  const godMode = page.getByRole("checkbox", { name: "Cho phép AI điều chỉnh khi bật God Mode" });
  await expect(godMode).toHaveAccessibleDescription(/Khám phá ở Cơ sở nghiên cứu, độ khó Thường/);
  await expect(page.getByText(/Adaptive Map 1|Mode 1/)).toHaveCount(0);
  await godMode.check();
  await nav.getByRole("link", { name: "Chạy thử" }).click();
  const submission = page.waitForRequest(request => request.url().endsWith("/api/bff/admin/adaptive/preview"));
  await page.getByRole("button", { name: "Chạy thử", exact: true }).click();
  expect((await submission).postDataJSON().configuration).toMatchObject({
    fixed: { id: "fixed", version: "1" }, pilot: { allowGodMode: true },
  });
  await expect(page.getByText("Dùng cấu hình dự phòng", { exact: true })).toBeVisible();
  const preview = page.locator('[role="status"]').filter({ hasText: "Dùng cấu hình dự phòng" });
  await expect(preview.getByText("Dự phòng mặc định", { exact: false })).toBeVisible();
  await expect(preview.getByText("fixed · 1", { exact: false })).toBeHidden();
  await preview.getByText("Chi tiết kỹ thuật", { exact: true }).click();
  await expect(preview.getByText("fixed · 1", { exact: false }).last()).toBeVisible();
  const publish = page.getByRole("button", { name: "Xuất bản cho trận mới" });
  await expect(publish).toBeEnabled();
  await before.uncheck();
  await expect(publish).toBeDisabled();
  await expect(page.getByText("Dùng cấu hình dự phòng", { exact: true })).toHaveCount(0);
});

test("chat word removal warns when another spelling remains blocked", async ({ page }) => {
  await page.goto("/admin/chat-words");
  await page.getByLabel("Thêm từ hoặc cụm từ").fill("muc cu");
  await page.getByRole("button", { name: "Thêm vào danh sách" }).click();
  await expect(page.getByText("Trùng với mục khác khi bỏ dấu")).toHaveCount(2);
  await page.getByRole("button", { name: "Gỡ mục mục cũ", exact: true }).click();
  await expect(page.getByText(/game vẫn chặn “mục cũ”/)).toBeVisible();
  await expect(page.getByRole("button", { name: "Gỡ mục muc cu", exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Gỡ mục muc cu", exact: true }).click();
  await expect(page.getByText(/game vẫn chặn/)).toHaveCount(0);
});

test("chat word changes survive failed saves and reset on cancel or success", async ({ page }) => {
  let shouldFail = true;
  let conflict = false;
  await page.route("**/api/bff/admin/chat-words", route => {
    expect(route.request().postDataJSON().expectedUpdatedAtUtc).toBe(conflict ? "2026-12-08T10:00:00Z" : null);
    if (conflict) return route.fulfill({ status: 409, json: { success: false } });
    const words = route.request().postDataJSON().words;
    return shouldFail
      ? route.fulfill({ status: 503, json: { success: false, message: "Lỗi lưu fixture" } })
      : route.fulfill({ json: { success: true, data: { words, updatedAtUtc: "2026-12-08T10:00:00Z" } } });
  });
  await page.goto("/admin/chat-words");
  const add = async () => {
    await page.getByLabel("Thêm từ hoặc cụm từ").fill("mục mới");
    await page.getByRole("button", { name: "Thêm vào danh sách" }).click();
  };
  const save = page.getByRole("button", { name: "Lưu thay đổi" });
  await expect(save).toBeDisabled();
  await page.getByRole("button", { name: "Gỡ mục mục cũ" }).click();
  await page.getByLabel("Thêm từ hoặc cụm từ").fill("MỤC CŨ");
  await page.getByRole("button", { name: "Thêm vào danh sách" }).click();
  await expect(save).toBeDisabled();
  await add();
  await page.getByLabel("Tìm trong danh sách").clear();
  await page.getByRole("button", { name: "Gỡ mục MỤC CŨ", exact: true }).click();
  const pending = page.getByText("2 thay đổi chưa lưu · Thêm 1 · Gỡ 1");
  await expect(pending).toBeVisible();
  await save.click();
  await expect(page.getByText("Không thể lưu danh sách.", { exact: true })).toBeVisible();
  await expect(pending).toBeVisible();
  await page.getByRole("button", { name: "Hủy thay đổi" }).click();
  await expect(page.getByRole("button", { name: "Gỡ mục mục cũ" })).toBeVisible();
  await expect(save).toBeDisabled();
  shouldFail = false;
  await add();
  await save.click();
  await expect(page.getByText("3/256 mục đang chặn")).toBeVisible();
  await expect(save).toBeDisabled();
  conflict = true;
  await page.getByLabel("Tìm trong danh sách").clear();
  await page.getByRole("button", { name: "Gỡ mục mục cũ" }).click();
  await save.click();
  await expect(page.getByText(/Bản nháp vẫn còn/)).toBeVisible();
  await expect(save).toBeEnabled();
});

test("profile issues stay on the matches page even when the dashboard is unavailable", async ({ page, request }) => {
  const api = "http://127.0.0.1:3422/__operations";
  await page.setViewportSize({ width: 390, height: 844 });
  await request.post(api);
  await page.goto("/admin");
  await expect(page.getByRole("link", { name: "1 người chơi đã đăng ký" })).toHaveAttribute("href", "/admin/users?role=PLAYER");
  const alerts = page.locator('a[href^="/admin/matches/profile-jobs"]');
  await expect(alerts).toHaveCount(0);
  await request.post(api, { data: { profileIssues: true } });
  await page.reload();
  await expect(alerts).toHaveCount(0);
  await page.goto("/admin/matches?tab=matches");
  await expect(page.getByRole("link", { name: "Hồ sơ AI cần kiểm tra" })).toBeVisible();
  await page.goto("/admin/matches/profile-jobs?status=failed");
  await expect(page).toHaveURL("/admin/matches/profile-jobs?status=failed");
  await expect(page.getByText("1 hồ sơ cần kiểm tra")).toBeVisible();
  await expect(page.getByRole("link", { name: /Xem trận/ })).toHaveAttribute("href", /14000000-0000-0000-0000-000000000002/);
  await page.goto("/admin/matches/profile-jobs?status=expired");
  await expect(page).toHaveURL("/admin/matches/profile-jobs?status=expired");
  await expect(page.getByText("1 hồ sơ cần kiểm tra")).toBeVisible();
  await expect(page.getByText("Không tìm thấy trận")).toBeVisible();
  await request.post(api, { data: { dashboardUnavailable: true } });
  await page.goto("/admin");
  await expect(page.getByText("Chưa tải được số liệu phòng, trận và người chơi.")).toBeVisible();
  await expect(alerts).toHaveCount(0);
});

test("configuration impact compares only matching game defaults, including detail and fallback", async ({ page, request }) => {
  const api = "http://127.0.0.1:3422/__configuration";
  await request.post(api, { data: { balanceDefaults: true } });
  await page.goto("/admin/remote-fixed?create=1&mapId=SciFi&gameVersion=0.1.1");
  const impact = page.getByRole("region", { name: "So sánh với mặc định trong game" });
  await expect(impact).toContainText("Không có khác biệt");
  await page.getByLabel("Tốc độ tuần tra (m/s)").fill("7");
  await expect(impact).toContainText("6.5");
  await expect(impact.locator("dt")).toHaveCount(1);
  await page.getByText("Thông số nâng cao", { exact: true }).click();
  const detection = page.getByLabel("Thời gian phát hiện (giây)");
  await detection.fill("2");
  await expect(impact.locator("dt")).toHaveCount(1);
  await detection.fill("3");
  await expect(impact.locator("dt")).toHaveCount(2);
  await page.getByLabel("Phiên bản game tương thích").selectOption("0.1.2");
  await expect(impact).toContainText("Chưa có bộ mặc định khớp");
  await expect(impact.locator("dt")).toHaveCount(0);
  await request.post(api, { data: { balanceDefaults: true, webOff: true } });
  await page.goto("/admin/remote-fixed/fixture-expedition");
  await expect(impact).toContainText("Nguồn Web đang tắt");
  await expect(impact.locator("dt")).toHaveText("Tốc độ tuần tra");
  expect((await (await request.get(api)).json()).data).toEqual([]);
});

test("reward simulation compares the unsaved draft and clears stale results without saving", async ({ page, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce");
  await page.setViewportSize({ width: 390, height: 844 });
  const saves: string[] = [];
  page.on("request", req => {
    if (req.method() === "POST" && req.url().endsWith("/economy/rewards")) saves.push(req.url());
  });
  await page.goto("/admin/economy");
  await page.getByText("Mô phỏng thưởng theo trận", { exact: true }).click();
  const form = page.getByRole("form", { name: "Mô phỏng thưởng" });
  await form.getByLabel("Kết quả").selectOption("LOSE");
  await form.getByLabel("Thời gian tham gia (phút)").fill("2");
  await page.getByLabel("Credits tối đa/phút", { exact: true }).fill("5");
  await form.getByRole("button", { name: "Tính thử" }).click();
  await expect(form).toContainText("8 Credits · 4 XP");
  await expect(form).toContainText("10 Credits · 4 XP");
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  await page.getByLabel("Credits tối đa/phút", { exact: true }).fill("6");
  await expect(form).not.toContainText("10 Credits");
  await form.getByLabel("Kết quả").selectOption("WIN");
  await form.getByRole("button", { name: "Tính thử" }).click();
  await expect(form.getByRole("alert")).toContainText("Không tính được thưởng");
  await expect(form).not.toContainText("0 Credits");
  expect(saves).toEqual([]);
});
