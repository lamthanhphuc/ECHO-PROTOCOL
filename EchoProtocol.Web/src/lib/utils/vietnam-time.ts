const timezone = "Asia/Ho_Chi_Minh";
const display = new Intl.DateTimeFormat("vi-VN", {
  timeZone: timezone, day: "2-digit", month: "2-digit", year: "numeric",
  hour: "2-digit", minute: "2-digit", hourCycle: "h23",
});

function parts(value: string | null | undefined) {
  if (!value) return null;
  const date = new Date(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?$/.test(value) ? value + "Z" : value);
  if (!Number.isFinite(date.getTime())) return null;
  return Object.fromEntries(display.formatToParts(date).map(({ type, value }) => [type, value]));
}

export function formatVietnamDateTime(value: string | null | undefined) {
  const time = parts(value);
  return time ? `${time.day}/${time.month}/${time.year} ${time.hour}:${time.minute}` : "—";
}

export function vietnamDateTimeInput(value: string | null | undefined) {
  const time = parts(value);
  return time ? `${time.year}-${time.month}-${time.day}T${time.hour}:${time.minute}` : "";
}

export function validCalendarDate(value: string) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value) || value.startsWith("0000")) return false;
  const date = new Date(value + "T00:00:00.000Z");
  return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 10) === value;
}

export function normalizeCalendarDate(value: string) {
  const date = value.trim();
  return /^\d{2}\/\d{2}\/\d{4}$/.test(date) ? date.split("/").reverse().join("-") : date;
}

export function formatCalendarDate(value: string) {
  return validCalendarDate(value) ? value.split("-").reverse().join("/") : "—";
}

export function vietnamMinuteUtc(local: string): string | null {
  const syntax = /^(\d{4}-\d{2}-\d{2})T(?:[01]\d|2[0-3]):[0-5]\d$/.exec(local);
  if (!syntax || !validCalendarDate(syntax[1])) return null;
  return new Date(local + ":00+07:00").toISOString();
}

export function vietnamDateTimeValue(fields: Pick<FormData, "get"> | Pick<URLSearchParams, "get">, name: string) {
  const day = normalizeCalendarDate(String(fields.get(name + "Date") ?? ""));
  return day ? day + "T" + String(fields.get(name + "Hour") ?? "00") + ":" + String(fields.get(name + "Minute") ?? "00") : "";
}

export function scheduledVietnamUtc(value: string, saved?: string | null) {
  // An untouched minute field keeps the original instant, including seconds.
  return saved && value === vietnamDateTimeInput(saved) ? saved : vietnamMinuteUtc(value);
}
