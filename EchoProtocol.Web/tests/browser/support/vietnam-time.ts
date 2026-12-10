import type { Locator, Page } from "@playwright/test";

export function activeVietnamWindow() {
  const now = Date.now();
  const local = (time: number) => new Date(time + 7 * 60 * 60_000).toISOString().slice(0, 19);
  return { starts: local(now - 5 * 60_000), ends: local(now + 60 * 60_000) };
}

export async function fillVietnamTime(scope: Page | Locator, label: string, value: string) {
  const [year, month, day] = value.slice(0, 10).split("-");
  await scope.getByRole("button", { name: "Mở lịch · " + label + " · Ngày", exact: true }).click();
  const calendar = scope.getByRole("dialog", { name: "Chọn ngày · " + label + " · Ngày", exact: true });
  await calendar.getByLabel("Năm").selectOption(year);
  await calendar.getByLabel("Tháng", { exact: true }).selectOption(month);
  await calendar.getByRole("button", { name: [day, month, year].join("/"), exact: true }).click();
  await scope.getByLabel(label + " · Giờ", { exact: true }).selectOption(value.slice(11, 13));
  await scope.getByLabel(label + " · Phút", { exact: true }).selectOption(value.slice(14, 16));
}
