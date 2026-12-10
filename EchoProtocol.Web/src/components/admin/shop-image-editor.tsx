"use client";

import { useState, type ChangeEvent } from "react";
import { ShopItemImage } from "@/components/ui/shop-item-image";

export function ShopImageEditor({ itemId, name }: { itemId: string; name: string }) {
  const [draft, setDraft] = useState("");
  const [version, setVersion] = useState(0);
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);

  async function choose(event: ChangeEvent<HTMLInputElement>) {
    const file = event.currentTarget.files?.[0];
    event.currentTarget.value = "";
    if (!file) return;
    setDraft("");
    setMessage("");
    if (!["image/png", "image/jpeg", "image/webp"].includes(file.type) || file.size > 5 * 1024 * 1024) {
      setMessage("Chọn ảnh PNG, JPG hoặc WebP tối đa 5 MB.");
      return;
    }
    setBusy(true);
    try {
      const bitmap = await createImageBitmap(file);
      try {
        const scale = Math.min(1, 520 / bitmap.width, 440 / bitmap.height);
        const canvas = document.createElement("canvas");
        canvas.width = Math.max(1, Math.round(bitmap.width * scale));
        canvas.height = Math.max(1, Math.round(bitmap.height * scale));
        const context = canvas.getContext("2d");
        if (!context) throw new Error();
        context.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
        const image = canvas.toDataURL("image/webp", 0.82);
        if (!image.startsWith("data:image/webp;base64,") || image.length > 349_528) throw new Error();
        setDraft(image);
      } finally { bitmap.close(); }
    } catch { setMessage("Không mở được ảnh này. Hãy chọn ảnh khác."); }
    finally { setBusy(false); }
  }

  async function save(image: string | null) {
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/admin/shop/items/" + encodeURIComponent(itemId) + "/image", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ image }),
      });
      const result = await response.json();
      if (!response.ok || !result.success) throw new Error();
      setDraft("");
      setVersion(Date.now());
      setMessage(image ? "Đã lưu ảnh vật phẩm." : "Đã dùng ảnh gốc trong game.");
    } catch { setMessage("Chưa lưu được ảnh. Hãy thử lại."); }
    finally { setBusy(false); }
  }

  return <details className="mt-4 rounded border border-[var(--line)] p-3">
    <summary className="cursor-pointer font-medium">Ảnh vật phẩm</summary>
    <div className="mt-3 flex flex-wrap items-start gap-4" aria-busy={busy}>
      <ShopItemImage itemId={itemId} name={name} version={version} />
      <div className="min-w-0 flex-1">
        <label className="admin-field">Chọn ảnh cho {name}<input className="input" type="file"
          accept="image/png,image/jpeg,image/webp" disabled={busy} onChange={choose} /></label>
        {draft && <div className="mt-3">
          <div role="img" aria-label="Ảnh xem trước" className="mb-3 h-28 w-36 rounded bg-black/20 bg-contain bg-center bg-no-repeat"
            style={{ backgroundImage: `url(${draft})` }} />
          <button type="button" className="button mr-2" disabled={busy} onClick={() => save(draft.split(",")[1])}>Lưu ảnh</button>
          <button type="button" className="button button-secondary" disabled={busy} onClick={() => setDraft("")}>Hủy</button>
        </div>}
        <button type="button" className="button button-secondary mt-3" disabled={busy} onClick={() => save(null)}>Dùng ảnh gốc</button>
        {message && <p role="status" className="muted mt-2 text-sm">{message}</p>}
      </div>
    </div>
  </details>;
}
