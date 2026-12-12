import { expect, test } from "@playwright/test";

test("login focuses missing fields and explains credential and lock errors without clearing input", async ({ page }) => {
  let calls = 0;
  let locked = false;
  await page.route("**/api/auth/login", route => {
    calls++;
    return route.fulfill({ status: locked ? 403 : 401,
      json: { success: false, errorCode: locked ? "ACCOUNT_LOCKED" : "INVALID_CREDENTIALS" } });
  });

  await page.goto("/login");
  const username = page.getByLabel("Tên đăng nhập");
  const password = page.getByLabel("Mật khẩu", { exact: true });
  const submit = page.getByRole("button", { name: "Đăng nhập", exact: true });
  await submit.press("Enter");
  await expect(username).toBeFocused();
  await expect(username).toHaveAccessibleDescription("Nhập tên đăng nhập.");
  await expect(password).toHaveAccessibleDescription("Nhập mật khẩu.");
  expect(calls).toBe(0);

  await username.fill("player-qa");
  await expect(username).toHaveAttribute("aria-invalid", "false");
  await submit.press("Enter");
  await expect(password).toBeFocused();
  await password.fill("ế".repeat(25));
  await submit.press("Enter");
  await expect(password).toHaveAccessibleDescription(/72 byte/);
  expect(calls).toBe(0);

  await password.fill("fixture-only");
  await page.getByRole("button", { name: "Hiện mật khẩu" }).press("Enter");
  await expect(password).toHaveAttribute("type", "text");
  await page.getByRole("button", { name: "Ẩn mật khẩu" }).press("Enter");
  await expect(password).toHaveAttribute("type", "password");
  await submit.press("Enter");
  await expect(page.getByText("Tên đăng nhập hoặc mật khẩu không đúng.")).toBeVisible();
  await expect(username).toHaveValue("player-qa");
  await expect(password).toHaveValue("fixture-only");

  locked = true;
  await submit.press("Enter");
  await expect(page.getByText(/Tài khoản đang bị khóa/)).toBeVisible();
});

test("registration retains valid fields and associates duplicate and mismatch errors with their inputs", async ({ page }) => {
  let requests = 0;
  await page.route("**/api/auth/register", route => {
    requests++;
    const code = requests === 1 ? "EMAIL_ALREADY_EXISTS" : requests === 2 ? "USERNAME_ALREADY_EXISTS" : null;
    return route.fulfill({ status: code ? 409 : 201, json: { success: !code, errorCode: code } });
  });
  await page.goto("/register?next=%2Fwallet%3Fproduct%3DWALLET_COIN_750");
  await expect(page.getByRole("heading", { level: 1, name: "Đăng ký" })).toBeVisible();
  await expect(page.getByRole("main").getByAltText("ECHO PROTOCOL")).toHaveCount(0);
  const email = page.getByLabel("Email");
  const username = page.getByLabel("Tài khoản", { exact: true });
  const password = page.getByLabel("Mật khẩu", { exact: true });
  const confirmation = page.getByLabel("Xác nhận mật khẩu");
  const submit = page.getByRole("button", { name: "Đăng ký", exact: true });

  await email.fill("bad-email");
  await username.fill("portal-test");
  await password.fill("abc");
  await confirmation.fill("other");
  await submit.press("Enter");
  await expect(email).toBeFocused();
  await expect(email).toHaveAccessibleDescription("Nhập địa chỉ email hợp lệ.");
  await expect(password).toHaveAccessibleDescription("Mật khẩu cần ít nhất 6 ký tự.");
  await expect(confirmation).toHaveAccessibleDescription("Mật khẩu xác nhận không khớp.");
  expect(requests).toBe(0);

  await email.fill("first@example.invalid");
  await password.fill("fixture-only");
  await confirmation.fill("fixture-only");
  await submit.press("Enter");
  await expect(email).toBeFocused();
  await expect(email).toHaveAccessibleDescription("Email này đã được sử dụng.");
  await expect(username).toHaveValue("portal-test");
  await expect(confirmation).toHaveValue("fixture-only");

  await email.fill("second@example.invalid");
  await submit.press("Enter");
  await expect(username).toBeFocused();
  await expect(username).toHaveAccessibleDescription("Tên tài khoản này đã được sử dụng.");
  await expect(email).toHaveValue("second@example.invalid");
  await username.fill("portal-new");
  await submit.press("Enter");
  await expect(page.getByRole("status")).toContainText("Đăng ký thành công");
  await expect(page.getByRole("link", { name: "Đăng nhập", exact: true }))
    .toHaveAttribute("href", "/login?next=%2Fwallet%3Fproduct%3DWALLET_COIN_750");
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(page.viewportSize()!.width);
});
