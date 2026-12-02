"use client";

import { useState, useSyncExternalStore, type FormEvent } from "react";

export interface AgreementDocuments {
  contentSha256: string;
  bundle: { bundleVersion: string; documents: { id: string; titleVi: string; bodyVi: string }[] };
}

const subscribeToHydration = () => () => {};

export function AgreementForm({ documents }: { documents: AgreementDocuments }) {
  const hydrated = useSyncExternalStore(subscribeToHydration, () => true, () => false);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const declarations = [
    ["adultConfirmed", "Tôi đã đủ 18 tuổi."],
    ["warningAcknowledged", "Tôi đã xem cảnh báo nội dung kinh dị, bạo lực và hiệu ứng ánh sáng."],
    ["termsAccepted", "Tôi đồng ý Điều khoản sử dụng."],
    ["privacyNoticeAcknowledged", "Tôi đã được cung cấp Chính sách quyền riêng tư."],
    ["communityAccepted", "Tôi đồng ý Quy tắc cộng đồng."],
    ["transactionsAccepted", "Tôi đồng ý Chính sách giao dịch."],
  ];
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const values = new FormData(event.currentTarget);
    setBusy(true); setError("");
    try {
      const response = await fetch("/api/bff/agreements", { method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ bundleVersion: documents.bundle.bundleVersion,
          contentSha256: documents.contentSha256, locale: "vi",
          ...Object.fromEntries(declarations.map(([name]) => [name, values.get(name) === "on"])) }) });
      const payload = await response.json();
      if (response.status === 409) { window.location.reload(); return; }
      if (!response.ok || !payload.success || !payload.data?.accepted)
        throw new Error(payload.message || "Chưa thể xác nhận. Vui lòng thử lại.");
      window.location.assign("/dashboard");
    } catch (reason) { setError(reason instanceof Error ? reason.message : "Không thể kết nối."); }
    finally { setBusy(false); }
  }
  return <form onSubmit={submit} className="mt-6 grid gap-4">
    {documents.bundle.documents.map((document) => <details className="panel p-4" key={document.id}>
      <summary>{document.titleVi}</summary><p className="mt-4 whitespace-pre-wrap">{document.bodyVi}</p>
    </details>)}
    {declarations.map(([name, label]) => <label className="flex gap-3" key={name}>
      <input type="checkbox" name={name} required />{label}
    </label>)}
    {error && <p role="alert">{error}</p>}
    <button className="button" disabled={!hydrated || busy}>Xác nhận và tiếp tục</button>
  </form>;
}
