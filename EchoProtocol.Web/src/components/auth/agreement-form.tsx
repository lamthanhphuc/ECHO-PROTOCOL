"use client";

import Link from "next/link";
import { useState, useSyncExternalStore, type FormEvent } from "react";
import { withPlayerReturn } from "@/lib/auth/player-return";
import type { ApiResponse } from "@/lib/types/common";
import { FieldError, FieldErrorSummary, FormError, focusFormField } from "./form-feedback";

export interface AgreementDocuments {
  contentSha256: string;
  bundle: { bundleVersion: string; documents: { id: string; titleVi: string; bodyVi: string }[] };
}

const groups = [
  { title: "Độ tuổi và cảnh báo", items: [
    { name: "adultConfirmed", label: "Tôi đã đủ 18 tuổi.", error: "Xác nhận bạn đã đủ 18 tuổi để tiếp tục." },
    { name: "warningAcknowledged", label: "Tôi đã xem cảnh báo nội dung kinh dị, bạo lực và hiệu ứng ánh sáng.", error: "Xác nhận bạn đã đọc cảnh báo nội dung." },
  ] },
  { title: "Điều khoản và chính sách", items: [
    { name: "termsAccepted", label: "Tôi đồng ý Điều khoản sử dụng.", error: "Xác nhận đồng ý Điều khoản sử dụng." },
    { name: "privacyNoticeAcknowledged", label: "Tôi đã được cung cấp Chính sách quyền riêng tư.", error: "Xác nhận bạn đã được cung cấp Chính sách quyền riêng tư." },
    { name: "communityAccepted", label: "Tôi đồng ý Quy tắc cộng đồng.", error: "Xác nhận đồng ý Quy tắc cộng đồng." },
    { name: "transactionsAccepted", label: "Tôi đồng ý Chính sách giao dịch.", error: "Xác nhận đồng ý Chính sách giao dịch." },
  ] },
];
const declarations = groups.flatMap(group => group.items);
const subscribeToHydration = () => () => {};

export function AgreementForm({ documents, destination }: { documents: AgreementDocuments; destination: string }) {
  const hydrated = useSyncExternalStore(subscribeToHydration, () => true, () => false);
  const [missing, setMissing] = useState<string[]>([]);
  const [error, setError] = useState("");
  const [expired, setExpired] = useState(false);
  const [busy, setBusy] = useState(false);
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    const form = event.currentTarget;
    const values = new FormData(form);
    setError("");
    setExpired(false);
    const unchecked = declarations.filter(({ name }) => !values.has(name)).map(({ name }) => name);
    setMissing(unchecked);
    if (unchecked.length) { focusFormField(form, unchecked[0]); return; }
    setBusy(true);
    try {
      const response = await fetch("/api/bff/agreements", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ bundleVersion: documents.bundle.bundleVersion,
          contentSha256: documents.contentSha256, locale: "vi",
          ...Object.fromEntries(declarations.map(({ name }) => [name, values.get(name) === "on"])) }),
      });
      if (response.status === 401) {
        setExpired(true);
        setError("Phiên đăng nhập đã hết hạn. Đăng nhập lại để tiếp tục xác nhận.");
        return;
      }
      const payload = await response.json() as ApiResponse<{ accepted: boolean }>;
      if (payload.errorCode === "AGREEMENT_VERSION_CHANGED") { window.location.reload(); return; }
      if (!response.ok || !payload.success || !payload.data?.accepted) {
        setError(payload.errorCode === "AGREEMENT_CONFIRMATION_REQUIRED"
          ? "Máy chủ chưa nhận đủ xác nhận. Kiểm tra các mục và thử lại."
          : "Chưa thể lưu xác nhận. Vui lòng thử lại.");
        return;
      }
      window.location.assign(destination);
    } catch {
      setError("Không thể kết nối hệ thống. Vui lòng thử lại.");
    } finally { setBusy(false); }
  }
  return <form method="post" onSubmit={submit} noValidate aria-busy={busy} className="mt-5 grid gap-4">
    <section aria-label="Văn bản chính sách" className="grid gap-2">
      <p className="muted text-sm">Phiên bản {documents.bundle.bundleVersion}</p>
      {documents.bundle.documents.map(document => <details className="panel rounded-lg p-3 sm:p-4" key={document.id}>
        <summary className="cursor-pointer py-1 font-semibold">{document.titleVi}</summary>
        <p className="mt-3 whitespace-pre-wrap break-words text-sm leading-relaxed">{document.bodyVi}</p>
      </details>)}
    </section>
    {groups.map(group => <fieldset className="grid min-w-0 gap-2 rounded-lg border border-[var(--line)] p-4" disabled={busy} key={group.title}>
      <legend className="px-1 font-semibold">{group.title}</legend>
      {group.items.map(({ name, label, error }) => {
        const invalid = missing.includes(name);
        return <div key={name}>
          <label htmlFor={name} className="flex cursor-pointer items-start gap-3 py-1 text-sm leading-relaxed">
            <input className="mt-0.5 h-5 w-5 shrink-0 accent-red-700" type="checkbox" id={name} name={name} required
              aria-invalid={invalid} aria-describedby={invalid ? name + "-error" : undefined}
              onChange={event => { if (event.target.checked) setMissing(current => current.filter(item => item !== name)); }} />
            <span>{label}</span>
          </label>
          <div className="pl-8"><FieldError id={name + "-error"} message={invalid ? error : undefined} /></div>
        </div>;
      })}
    </fieldset>)}
    <FieldErrorSummary count={missing.length} />
    <FormError message={error} />
    {expired && <Link className="text-sm text-[#f0c1b8] underline" href={withPlayerReturn("/login?expired=1", destination)}>Đăng nhập lại</Link>}
    <button className="button justify-self-start" type="submit" disabled={!hydrated || busy}>
      {busy ? "Đang xác nhận…" : "Xác nhận và tiếp tục"}
    </button>
  </form>;
}
