import { fillVietnamTime } from "./support/vietnam-time";
import { expect, test } from "@playwright/test";

test("buy a catalog item, view the balance and equip it from the account inventory", async ({ page, context, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce");
  await page.goto("/wallet/ledger");
  await expect(page).toHaveURL(/\/login\?next=%2Fwallet%2Fledger$/);
  expect((await context.request.post("/api/bff/player/purchase", {
    headers: { Origin: "http://127.0.0.1:3421" }, data: {},
  })).status()).toBe(401);
  const token = ["fixture", Buffer.from(JSON.stringify({ sub: "commerce-fixture", unique_name: "Player",
    role: "PLAYER", exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url"), "fixture"].join(".");
  await context.addCookies([{ name: "echo_session", value: token, url: "http://127.0.0.1:3421" }]);
  await page.goto("/shop");
  await expect(page.getByRole("heading", { name: "Field Scanner" })).toBeVisible();
  const balance = page.getByRole("group", { name: "Số dư Credits" });
  await expect(balance).toContainText("100 Credits");
  await expect(balance.getByRole("link")).toHaveCount(0);
  const buy = page.getByRole("button", { name: "Mua", exact: true }).first();
  const dialog = page.getByRole("dialog", { name: "Xác nhận mua vật phẩm" });
  let posts = 0;
  page.on("request", req => { if (req.method() === "POST" && req.url().endsWith("/api/bff/player/purchase")) posts++; });
  await buy.click();
  await expect(dialog).toContainText("Sở hữu vĩnh viễn");
  await expect(dialog).toContainText("70 Credits");
  await dialog.getByRole("button", { name: "Hủy" }).click();
  await expect(buy).toBeFocused();
  await buy.press("Enter");
  await expect(dialog).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(dialog).toBeHidden();
  expect(posts).toBe(0);
  await expect(balance).toContainText("100 Credits");
  await buy.click();
  await dialog.getByRole("button", { name: "Xác nhận mua", exact: true }).press("Enter");
  await page.keyboard.press("Enter");
  await expect(page.getByText("Đã sở hữu")).toBeVisible();
  await expect(balance).toContainText("70 Credits");
  expect(posts).toBe(1);
  await page.goto("/inventory");
  await page.getByRole("link", { name: "Đã mua", exact: true }).click();
  await expect(page.getByText("Astronaut · Mặc định")).toHaveCount(0);
  await page.getByRole("link", { name: "Xem giao dịch" }).click();
  await expect(page.getByText("100 → 70 Credits")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Field Scanner" })).toBeVisible();
  await page.getByRole("link", { name: "Xem kho đồ" }).click();
  await page.getByLabel("Dụng cụ đội").selectOption({ label: "Field Scanner" });
  await page.getByRole("button", { name: "Lưu trang bị" }).click();
  await expect(page.getByRole("status")).toContainText("Đã lưu");
  await page.reload();
  await expect(page.getByLabel("Dụng cụ đội")).toHaveValue("12000000-0000-0000-0000-000000000001");
  await page.goto("/wallet/ledger");
  await expect(page.getByRole("listitem").filter({ hasText: /Field Scanner.*-30.*70/ })).toBeVisible();
});

test("Credits checkout sends the current sale batch and the storefront refreshes stock", async ({ page, context, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce");
  const token = ["fixture", Buffer.from(JSON.stringify({ sub: "commerce-fixture", unique_name: "Player",
    role: "PLAYER", exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url"), "fixture"].join(".");
  await context.addCookies([{ name: "echo_session", value: token, url: "http://127.0.0.1:3421" }]);
  await page.goto("/shop");
  await expect(page.getByText(/Còn 1 \/ 1 suất/)).toBeVisible();
  await expect(page.getByText(/Đợt bán còn \d/)).toBeVisible();
  await page.getByRole("button", { name: "Mua", exact: true }).last().click();
  await page.getByRole("button", { name: "Xác nhận mua", exact: true }).click();
  await expect(page.getByText("Hết suất", { exact: true })).toBeVisible();
});

test("returning to an open shop shows regular sale after an admin ends a sold-out batch", async ({ browser, page, context, request }, testInfo) => {
  await request.post("http://127.0.0.1:3422/__commerce", { data: { soldOutSale: true } });
  const url = "http://127.0.0.1:3421";
  function account(sub: string, role: string) {
    const payload = Buffer.from(JSON.stringify({ sub, unique_name: role, role,
      exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
    return { name: "echo_session", value: `fixture.${payload}.fixture`, url };
  }
  await context.addCookies([account("commerce-fixture", "PLAYER")]);
  await page.goto("/shop");
  await expect(page.getByText("Hết suất", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Tải lại cửa hàng" })).toHaveCount(0);

  const adminContext = await browser.newContext({ baseURL: url, viewport: testInfo.project.use.viewport });
  try {
    await adminContext.addCookies([account("commerce-admin-fixture", "ADMIN")]);
    const admin = await adminContext.newPage();
    await admin.goto("/admin/economy?tab=items");
    const batch = admin.getByRole("row", { name: /Limited Coat.*Hết suất/ });
    await batch.getByRole("button", { name: "Kết thúc sớm" }).click();
    const end = admin.getByRole("dialog", { name: /Kết thúc sớm/ });
    await end.getByLabel("Sau khi kết thúc").selectOption("regular");
    await end.getByRole("button", { name: "Xác nhận kết thúc" }).click();
    await expect(admin.getByText("Đã kết thúc đợt bán.")).toBeVisible();
    await page.bringToFront();
    await page.evaluate(() => window.dispatchEvent(new Event("focus")));
    await expect(page.getByText("Hết suất", { exact: true })).toHaveCount(0);
    await expect(page.getByRole("button", { name: "Mua", exact: true })).toHaveCount(2);
    await expect(page).toHaveURL(/\/shop$/);
    await page.goto("/shop?page=2");
    const filter = page.getByRole("combobox", { name: "Loại vật phẩm" });
    await filter.selectOption("CHARACTER_OUTFIT");
    await expect(page).toHaveURL(/\/shop\?category=CHARACTER_OUTFIT$/);
    await expect(page.getByRole("heading", { name: "Limited Coat" })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Field Scanner" })).toHaveCount(0);
    await filter.selectOption("");
    await expect(page).toHaveURL(/\/shop$/);
    await expect(page.getByRole("heading", { name: "Field Scanner" })).toBeVisible();
  } finally {
    await adminContext.close();
  }
});

test("admin schedules a Credits sale using Vietnam time", async ({ page, context, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce");
  const token = ["fixture", Buffer.from(JSON.stringify({ sub: "commerce-admin-fixture", unique_name: "Admin",
    role: "ADMIN", exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url"), "fixture"].join(".");
  await context.addCookies([{ name: "echo_session", value: token, url: "http://127.0.0.1:3421" }]);
  await page.goto("/admin/economy?tab=items");
  await page.getByRole("button", { name: "Tạo đợt bán", exact: true }).click();
  const form = page.getByRole("form", { name: "Tạo đợt bán giới hạn" });
  await form.getByRole("combobox", { name: "Mặt hàng", exact: true }).selectOption({ label: "Limited Coat" });
  await page.getByLabel("Tổng suất").fill("2");
  await fillVietnamTime(page, "Bắt đầu (giờ Việt Nam)", "2026-12-20T18:00");
  await fillVietnamTime(page, "Kết thúc (giờ Việt Nam)", "2026-12-20T21:00");
  await form.getByRole("button", { name: "Tạo đợt bán", exact: true }).click();
  await expect(page.getByRole("status")).toContainText("Đã lưu đợt bán");
  const batch = page.getByRole("row", { name: /Limited Coat.*0 \/ 2.*18:00.*21:00.*Sắp mở bán/ });
  await expect(batch).toBeVisible();
  await expect(batch.getByText("0% đã bán", { exact: true })).toBeVisible();
  await expect(batch.getByRole("cell", { name: "0 0 giao dịch", exact: true })).toBeVisible();
  await batch.getByRole("button", { name: "Kết thúc sớm" }).click();
  const end = page.getByRole("dialog", { name: /Kết thúc sớm/ });
  await end.getByLabel("Sau khi kết thúc").selectOption("regular");
  await end.getByRole("button", { name: "Xác nhận kết thúc" }).click();
  await expect(page.getByRole("status")).toContainText("Đã kết thúc đợt bán");
  await expect(page.getByRole("row", { name: /Limited Coat.*Kết thúc sớm.*Trở lại bán thường/ })).toBeVisible();
});

test("admin previews and replaces the correct catalog image and can restore the game image", async ({ page, context, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce", { data: { rental: true } });
  const payload = Buffer.from(JSON.stringify({ sub: "commerce-admin-fixture", role: "ADMIN", unique_name: "Admin",
    exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: "http://127.0.0.1:3421" }]);
  await page.goto("/admin/economy?tab=items");
  const pricing = page.getByRole("table", { name: "Giá vật phẩm" });
  await pricing.getByRole("row", { name: /Field Scanner/ }).getByRole("button", { name: "Chỉnh sửa" }).click();
  await page.getByText("Ảnh vật phẩm", { exact: true }).click();
  const imageUrl = "/shop-images/12000000-0000-0000-0000-000000000001";
  const original = await (await request.get(imageUrl)).body();
  await page.getByLabel("Chọn ảnh cho Field Scanner").setInputFiles("public/media/shop/12000000-0000-0000-0000-000000000002.webp");
  await expect(page.getByRole("img", { name: "Ảnh xem trước" })).toBeVisible();
  await page.getByRole("button", { name: "Lưu ảnh", exact: true }).click();
  await expect(page.getByText("Đã lưu ảnh vật phẩm.")).toBeVisible();
  expect(await (await request.get(imageUrl)).body()).not.toEqual(original);
  await page.getByRole("button", { name: "Dùng ảnh gốc" }).click();
  await expect(page.getByText("Đã dùng ảnh gốc trong game.")).toBeVisible();
  expect(await (await request.get(imageUrl)).body()).toEqual(original);
});

test("admin catalog thumbnails retain their colors in Chromium automatic dark mode", async ({ page, context, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce", { data: { catalogImages: true } });
  const payload = Buffer.from(JSON.stringify({ sub: "commerce-admin-fixture", role: "ADMIN", unique_name: "Admin",
    exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url");
  await context.addCookies([{ name: "echo_session", value: "fixture." + payload + ".fixture", url: "http://127.0.0.1:3421" }]);
  await page.goto("/admin/economy?tab=items");
  const table = page.getByRole("table", { name: "Giá vật phẩm" });
  const cdp = await context.newCDPSession(page);
  for (const name of ["Máy ngụy trang", "Cursed Priest", "Door Jammer"]) {
    const thumbnail = table.getByRole("img", { name, exact: true });
    await thumbnail.evaluate((image: HTMLImageElement) => image.decode());
    await thumbnail.scrollIntoViewIfNeeded();
    // Exclude the rounded border, whose antialiasing can vary by one color level.
    const bounds = (await thumbnail.boundingBox())!;
    const clip = {
      x: Math.ceil(bounds.x) + 4,
      y: Math.ceil(bounds.y) + 4,
      width: Math.floor(bounds.width) - 8,
      height: Math.floor(bounds.height) - 8,
    };
    const normal = await page.screenshot({ clip, animations: "disabled" });
    await cdp.send("Emulation.setAutoDarkModeOverride", { enabled: true });
    const withAutoDark = await page.screenshot({ clip, animations: "disabled" });
    expect(withAutoDark.equals(normal), name).toBe(true);
    await cdp.send("Emulation.setAutoDarkModeOverride", { enabled: false });
  }
  const rentals = page.getByRole("table", { name: "Dụng cụ 24 giờ" });
  await rentals.getByRole("row", { name: /Máy ngụy trang/ }).getByRole("button", { name: "Chỉnh sửa" }).click();
  await expect(page.getByRole("dialog", { name: "Gói 24 giờ · Máy ngụy trang" })).toBeVisible();
  await expect(page.getByRole("form", { name: "Máy ngụy trang" })).toBeVisible();
});

test("admin configures a tool rental and the player buys it with Credits", async ({ page, context, request }) => {
  await request.post("http://127.0.0.1:3422/__commerce", { data: { rental: true } });
  async function useAccount(role: "PLAYER" | "ADMIN") {
    const token = ["fixture", Buffer.from(JSON.stringify({ sub: role === "ADMIN" ? "commerce-admin-fixture" : "commerce-fixture",
      unique_name: role, role, exp: Math.floor(Date.now() / 1000) + 3600 })).toString("base64url"), "fixture"].join(".");
    await context.addCookies([{ name: "echo_session", value: token, url: "http://127.0.0.1:3421" }]);
  }
  await useAccount("ADMIN");
  await page.goto("/admin/economy?tab=items");
  const rentals = page.getByRole("table", { name: "Dụng cụ 24 giờ" });
  await expect(rentals.getByRole("columnheader", { name: "Lượt thuê 30 ngày" })).toBeVisible();
  await expect(rentals.getByRole("columnheader", { name: "Credits thuê 30 ngày" })).toBeVisible();
  await expect(rentals.getByRole("columnheader", { name: "Thuê lại trong 7 ngày" })).toBeVisible();
  const scanner = rentals.getByRole("row", { name: /Field Scanner/ });
  await expect(scanner.getByRole("cell", { name: "3", exact: true })).toBeVisible();
  await expect(scanner.getByRole("cell", { name: "95", exact: true })).toBeVisible();
  await expect(scanner.getByRole("cell", { name: /50%.*1 \/ 2 người/ })).toBeVisible();
  await expect(page.getByText(/Giá tham chiếu · 25 Credits/)).toBeVisible();
  await rentals.getByRole("row", { name: /Field Scanner/ }).getByRole("button", { name: "Chỉnh sửa" }).click();
  const form = page.getByRole("form", { name: "Field Scanner" });
  await form.getByRole("button", { name: "Dùng giá tham chiếu" }).click();
  await expect(form.getByLabel("Giá gói (Credits)")).toHaveValue("25");
  await form.getByLabel("Suất mỗi ngày").fill("0");
  await form.getByRole("button", { name: "Lưu gói 24 giờ" }).click();
  await expect(rentals.getByText("Tạm dừng bán", { exact: true })).toBeVisible();
  await rentals.getByRole("row", { name: /Field Scanner/ }).getByRole("button", { name: "Chỉnh sửa" }).click();
  await expect(form.getByLabel("Suất mỗi ngày")).toHaveValue("0");
  await form.getByLabel("Suất mỗi ngày").fill("20");
  await form.getByRole("button", { name: "Lưu gói 24 giờ" }).click();
  await expect(page.getByRole("status")).toContainText("Đã cập nhật");
  await expect(rentals.getByRole("row", { name: /Field Scanner/ }).getByRole("cell", { name: "20", exact: true })).toHaveCount(2);

  await useAccount("PLAYER");
  await page.goto("/shop");
  await expect(page.getByText(/Gói 24 giờ · Còn 20 \/ 20 suất hôm nay/)).toBeVisible();
  await expect.poll(() => page.getByRole("img", { name: "Field Scanner" }).evaluate(image => (image as HTMLImageElement).naturalWidth)).toBeGreaterThan(64);
  await expect(page.getByText(/Suất mới sau \d/)).toBeVisible();
  await page.getByRole("button", { name: "Thuê 24 giờ" }).click();
  const rentalReview = page.getByRole("dialog", { name: "Xác nhận thuê 24 giờ" });
  await expect(rentalReview).toContainText("Dự kiến hết hạn");
  await expect(rentalReview).toContainText("25 Credits");
  await rentalReview.getByRole("button", { name: "Xác nhận thuê", exact: true }).click();
  await expect(page.getByText(/Còn 19 \/ 20 suất hôm nay/)).toBeVisible();
  await expect(page.getByRole("group", { name: "Số dư Credits" })).toContainText("75 Credits");
  await expect(page.getByText(/Còn (24 giờ 0|23 giờ 59) phút · Đến/)).toBeVisible();
  await page.goto("/inventory?source=purchased");
  await expect(page.getByText(/Dùng đến/)).toBeVisible();
  await page.getByRole("link", { name: "Xem giao dịch" }).click();
  await expect(page.getByText(/Gói 24 giờ · Hết hạn lúc/)).toBeVisible();
});
