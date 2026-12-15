import type { SearchParams } from "@/lib/types/common";
import { formatNumber, param } from "@/lib/utils/format";
import { validCalendarDate, vietnamDateTimeInput, vietnamDateTimeValue, vietnamMinuteUtc } from "@/lib/utils/vietnam-time";

export type TransactionField = {
  name: string;
  label: string;
  options?: { value: string; text: string }[];
  type?: "guid" | "decimal" | "integer" | "signed";
  maxLength?: number;
};

export const userFields = [{ name: "username", label: "Tên tài khoản hoặc tên hiển thị", maxLength: 64 }];
export const walletTypes = ["MATCH_REWARD", "PURCHASE", "PAYMENT_FULFILLMENT", "ADMIN_GRANT", "EVENT_GIFT"];
export const paymentStatuses = ["CREATED", "PENDING_PAYMENT", "PAID", "FULFILLED", "FAILED", "CANCELLED", "EXPIRED"];
export const purchaseCategories = ["CHARACTER", "CHARACTER_OUTFIT", "TEAM_TOOL", "PET", "PET_SKIN"];

export function rangeFields(min: string, max: string, type: "decimal" | "integer" | "signed" = "integer"): TransactionField[] {
  return [{ name: min, label: "Từ", type }, { name: max, label: "Đến", type }];
}

const guid = /^(?:[a-f\d]{32}|[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12})$/i;
const iso = /^(\d{4}-\d{2}-\d{2})T(?:[01]\d|2[0-3]):[0-5]\d(?::[0-5]\d(?:\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})?$/i;

function parsedUtc(value: string) {
  if (!value) return "";
  const match = iso.exec(value);
  if (!match || !validCalendarDate(match[1])) return null;
  const timestamp = match[2] ? value : value + "Z";
  return Number.isFinite(Date.parse(timestamp)) ? timestamp : null;
}

export function parseTransactions(raw: SearchParams, fields: TransactionField[], ranges: [string, string][], paidDate = false) {
  const errors: Record<string, string> = {};
  const values: Record<string, string> = {};
  for (const field of fields) {
    const value = param(raw[field.name]).trim();
    if (!value) continue;
    values[field.name] = value;
    if (field.options && !field.options.some(option => option.value === value)) {
      errors[field.name] = "Chọn một giá trị trong danh sách.";
    } else if (field.type === "guid" && !guid.test(value)) {
      errors[field.name] = field.label + " chưa đúng định dạng.";
    } else if (field.maxLength && value.length > field.maxLength) {
      errors[field.name] = field.label + " chỉ được tối đa " + field.maxLength + " ký tự.";
    } else if (field.type === "decimal" && !/^\d{1,15}(?:\.\d{1,2})?$/.test(value)) {
      errors[field.name] = "Nhập số tiền từ 0 với tối đa 2 chữ số thập phân.";
    } else if ((field.type === "integer" || field.type === "signed")
      && (!/^-?\d{1,10}$/.test(value) || Number(value) < (field.type === "signed" ? -2147483648 : 0) || Number(value) > 2147483647)) {
      errors[field.name] = "Nhập số Credits nguyên trong giới hạn cho phép.";
    }
  }
  for (const [min, max] of ranges) {
    if (values[min] && values[max] && !errors[min] && !errors[max] && Number(values[min]) > Number(values[max])) {
      errors[max] = "Giá trị đến phải lớn hơn hoặc bằng giá trị từ.";
    }
  }

  if (paidDate && param(raw.dateBy) === "paid") values.dateBy = "paid";
  const form = { get: (key: string) => param(raw[key]) };
  const local: Record<string, string> = {};
  for (const edge of ["from", "to"] as const) {
    const key = edge + "Utc";
    const entered = raw[edge + "Date"] !== undefined;
    if (!entered) {
      const input = param(raw[key]);
      const timestamp = parsedUtc(input);
      if (timestamp === null) errors[key] = "Ngày giờ cần có định dạng hợp lệ.";
      if (input) values[key] = timestamp ?? input;
      local[edge] = vietnamDateTimeInput(timestamp);
      continue;
    }

    const wall = vietnamDateTimeValue(form, edge);
    local[edge] = wall;
    if (!wall) continue;
    const previous = parsedUtc(param(raw[edge === "from" ? "previousFromUtc" : "previousToUtc"]));
    const utc = vietnamMinuteUtc(wall);
    if (!utc) {
      errors[key] = "Chọn ngày giờ hợp lệ theo giờ Việt Nam.";
    } else if (previous && vietnamDateTimeInput(previous) === wall) {
      values[key] = previous;
    } else {
      // Admin's upper bound includes every timestamp in the selected minute.
      values[key] = edge === "to" ? utc.slice(0, 17) + "59.999999Z" : utc;
    }
  }
  if (!errors.fromUtc && !errors.toUtc && values.fromUtc && values.toUtc
    && Date.parse(values.fromUtc) > Date.parse(values.toUtc)) {
    errors.toUtc = "Ngày giờ kết thúc phải bằng hoặc sau ngày giờ bắt đầu.";
  }
  return { values, local, errors, page: Math.max(1, Math.min(100000, parseInt(param(raw.page), 10) || 1)) };
}

export function paymentProductOptions(products: { productReference: string; walletCredit: number }[], selected: string, history: string[] = []) {
  const options = new Map(products.map(item => [item.productReference,
    "Gói " + formatNumber(item.walletCredit) + " Credits hiện tại · " + item.productReference]));
  for (const code of [...history, selected]) {
    if (code && !options.has(code)) options.set(code, "Mã sản phẩm · " + code);
  }
  return [...options].map(([value, text]) => ({ value, text }));
}
