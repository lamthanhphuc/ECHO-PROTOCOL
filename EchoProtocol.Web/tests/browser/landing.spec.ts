import { expect, test } from "@playwright/test";

test("link previews use the runtime public origin and a reachable image", async ({ request, baseURL }) => {
  const response = await request.get("/", { headers: { "User-Agent": "facebookexternalhit/1.1" } });
  expect(response.ok()).toBeTruthy();
  const url = new URL("/media/facility.webp", baseURL).href;
  expect(await response.text()).toContain(`property="og:image" content="${url}"`);
  const image = await request.get(url);
  expect(image.status()).toBe(200);
  expect(image.headers()["content-type"]).toContain("image/webp");
});

test("landing navigation, maps and gallery work by keyboard and pointer", async ({ page }) => {
  await page.goto("/");
  const header = page.locator("header");
  const mobileMenu = header.locator("summary").filter({ hasText: "Mục lục" });
  const usesMobileMenu = page.viewportSize()!.width <= 880;
  if (usesMobileMenu) {
    await expect(mobileMenu).toBeVisible();
    await mobileMenu.click();
  }
  await header.getByRole("link", { name: "Môi trường" }).click();
  await expect(page).toHaveURL(/#maps$/);
  await expect.poll(async () => Math.round((await header.boundingBox())!.y)).toBe(0);

  const maps = page.locator("#maps");
  await maps.getByRole("button", { name: "Môi trường tiếp theo" }).click();
  await expect(maps.getByRole("heading", { name: "Vùng ngập" })).toBeVisible();
  await maps.getByRole("button", { name: "Ảnh 5 / 5", exact: true }).click();
  await expect(maps.getByRole("img", { name: "Quái vật bò sát" })).toBeVisible();

  await maps.getByRole("button", { name: "Môi trường tiếp theo" }).click();
  await expect(maps.getByRole("heading", { name: "Vùng ngập · Săn alien" })).toBeVisible();

  if (usesMobileMenu) await mobileMenu.click();
  await header.getByRole("link", { name: "Trưng bày" }).click();
  const gallery = page.locator("#gallery");
  await page.route("https://www.youtube-nocookie.com/**", (route) => route.fulfill({ body: "Player stub" }));
  await expect(gallery.locator("iframe")).toHaveCount(0);
  await gallery.getByRole("button", { name: /Phát ECHO PROTOCOL/ }).click();
  await expect(gallery.locator("iframe")).toHaveAttribute("src", /eWeeLHnXCnA/);

  await gallery.getByRole("button", { name: "Hình ảnh" }).click();
  const menu = gallery.getByRole("button", { name: "Menu chính" });
  await menu.focus();
  await page.keyboard.press("Enter");
  const dialog = page.getByRole("dialog");
  await expect(dialog).toBeVisible();
  await page.keyboard.press("ArrowRight");
  await expect(dialog.getByRole("img", { name: "Phòng chờ" })).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(dialog).toBeHidden();

  await header.getByRole("link", { name: "Đăng nhập" }).click();
  await expect(page).toHaveURL(/\/login$/);
  await page.goto("/admin");
  await expect(page).toHaveURL(/\/login\?next=%2Fadmin/);
});

test("mobile landing keeps the main action visible and closes the table of contents by keyboard", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 760 });
  await page.emulateMedia({ reducedMotion: "reduce" });
  await page.goto("/");
  const header = page.locator("header");
  const menu = header.locator("summary").filter({ hasText: "Mục lục" });
  const navigation = header.getByRole("navigation", { name: "Mục lục trang chủ" });
  await expect(header.getByRole("link", { name: "Đăng nhập" })).toBeVisible();
  await expect(navigation).toBeHidden();
  const primary = page.getByRole("link", { name: "Khám phá chế độ chơi" });
  await expect(primary).toBeInViewport({ ratio: 1 });
  expect((await header.boundingBox())!.height).toBeLessThan(72);

  await menu.focus();
  await page.keyboard.press("Enter");
  await expect(navigation).toBeVisible();
  await page.keyboard.press("Tab");
  await expect(navigation.getByRole("link", { name: "Giới thiệu" })).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(navigation).toBeHidden();
  await expect(menu).toBeFocused();

  await menu.press("Enter");
  const mapsLink = navigation.getByRole("link", { name: "Môi trường" });
  await mapsLink.press("Enter");
  await expect(page).toHaveURL(/#maps$/);
  await expect(navigation).toBeHidden();
  const maps = page.locator("#maps");
  await expect(maps).toBeFocused();
  expect((await maps.boundingBox())!.y).toBeGreaterThanOrEqual((await header.boundingBox())!.height);
  await page.getByRole("button", { name: "Môi trường tiếp theo" }).click();
  await expect(page.getByRole("heading", { name: "Vùng ngập" })).toBeVisible();

  await primary.click();
  await expect(page).toHaveURL(/#game-modes$/);
  await expect(page.getByRole("heading", { name: "Hướng dẫn chơi" })).toBeInViewport();
  await page.getByRole("button", { name: "Hình ảnh", exact: true }).click();
  await page.getByRole("link", { name: "Xem trailer", exact: true }).click();
  await expect(page).toHaveURL(/#trailer$/);
  const play = page.getByRole("button", { name: /Phát ECHO PROTOCOL/ });
  await expect(play).toBeVisible();
  await page.getByRole("button", { name: "Hình ảnh", exact: true }).click();
  await expect(page).toHaveURL(/#gallery$/);
  await page.getByRole("link", { name: "Xem trailer", exact: true }).click();
  await expect(play).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
});

test("browser Back from login after an admin redirect opens the landing page", async ({ page }) => {
  await page.goto("/admin");
  await expect(page).toHaveURL(/\/login\?next=%2Fadmin/);
  await page.waitForFunction(() => history.state?.loginBackToHome === true);
  await page.goBack();
  await expect(page).toHaveURL("/");
  await expect(page.locator("header").getByRole("link", { name: "Đăng nhập" })).toBeVisible();
});

test("browser Back from login opened on the landing page returns there", async ({ page }) => {
  await page.goto("/");
  await page.locator("header").getByRole("link", { name: "Đăng nhập" }).click();
  await expect(page).toHaveURL(/\/login$/);
  await page.waitForFunction(() => history.state?.loginBackToHome === true);
  await page.goBack();
  await expect(page).toHaveURL("/");
  await expect(page.locator("header").getByRole("link", { name: "Đăng nhập" })).toBeVisible();
});
