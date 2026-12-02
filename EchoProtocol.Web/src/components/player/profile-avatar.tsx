"use client";

import { useCallback, useEffect, useRef, useState } from "react";

const width = 256;
const height = 332;
const endpoint = "/api/bff/player/avatar";

function canvasContext(canvas: HTMLCanvasElement) {
  const context = canvas.getContext("2d");
  if (!context) throw new Error("Không thể hiển thị ảnh.");
  return context;
}

// Unity RGB24 stores the bottom row first.
function convertPixels(image: ImageData, rgb: Uint8Array, encode: boolean) {
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const output = (y * width + x) * 4;
      const input = ((height - 1 - y) * width + x) * 3;
      for (let channel = 0; channel < 3; channel++) {
        if (encode) rgb[input + channel] = image.data[output + channel];
        else image.data[output + channel] = rgb[input + channel];
      }
      if (!encode) image.data[output + 3] = 255;
    }
  }
}

async function avatarRequest(method = "GET", pixels?: string, signal?: AbortSignal) {
  const response = await fetch(endpoint, {
    method, signal,
    ...(pixels ? { headers: { "Content-Type": "application/json" }, body: JSON.stringify({ pixels }) } : {}),
  });
  if (!response.ok) throw new Error("Không thể cập nhật ảnh đại diện. Vui lòng thử lại.");
  const result = await response.json() as { data?: { pixels?: string } };
  if (typeof result.data?.pixels !== "string") throw new Error("Không thể đọc ảnh đại diện.");
  return result.data.pixels;
}

export function ProfileAvatar({ displayName }: { displayName: string }) {
  const fileInput = useRef<HTMLInputElement>(null);
  const [saved, setSaved] = useState("");
  const [draft, setDraft] = useState("");
  const [busy, setBusy] = useState(true);
  const [message, setMessage] = useState("");
  const pixels = draft || saved;

  useEffect(() => {
    const controller = new AbortController();
    avatarRequest("GET", undefined, controller.signal)
      .then(setSaved)
      .catch(() => { if (!controller.signal.aborted) setMessage("Không thể tải ảnh đại diện."); })
      .finally(() => { if (!controller.signal.aborted) setBusy(false); });
    return () => controller.abort();
  }, []);

  const drawAvatar = useCallback((canvas: HTMLCanvasElement | null) => {
    if (!pixels || !canvas) return;
    try {
      const rgb = Uint8Array.from(atob(pixels), char => char.charCodeAt(0));
      if (rgb.length !== width * height * 3) throw new Error();
      const context = canvasContext(canvas);
      const image = context.createImageData(width, height);
      convertPixels(image, rgb, false);
      context.putImageData(image, 0, 0);
    } catch { setMessage("Không thể hiển thị ảnh đại diện."); }
  }, [pixels]);

  async function choose(file?: File) {
    if (!file) return;
    setMessage("");
    if (!["image/png", "image/jpeg", "image/webp"].includes(file.type) || file.size > 5 * 1024 * 1024) {
      setMessage("Chọn ảnh PNG, JPG hoặc WebP tối đa 5 MB.");
      return;
    }
    setBusy(true);
    try {
      const bitmap = await createImageBitmap(file);
      try {
        const image = document.createElement("canvas");
        image.width = width;
        image.height = height;
        const context = canvasContext(image);
        context.fillStyle = "#121212";
        context.fillRect(0, 0, width, height);
        const scale = Math.max(width / bitmap.width, height / bitmap.height);
        const w = bitmap.width * scale;
        const h = bitmap.height * scale;
        context.drawImage(bitmap, (width - w) / 2, (height - h) / 2, w, h);
        const rgb = new Uint8Array(width * height * 3);
        convertPixels(context.getImageData(0, 0, width, height), rgb, true);
        setDraft(btoa(Array.from(rgb, byte => String.fromCharCode(byte)).join("")));
      } finally { bitmap.close(); }
    } catch { setMessage("Không thể mở ảnh này."); }
    finally { setBusy(false); }
  }

  async function change(method: "PUT" | "DELETE") {
    setBusy(true);
    setMessage("");
    try {
      setSaved(await avatarRequest(method, method === "PUT" ? draft : undefined));
      setDraft("");
      setMessage(method === "PUT" ? "Đã lưu ảnh đại diện." : "Đã dùng ảnh mặc định.");
    } catch { setMessage("Không thể lưu thay đổi. Vui lòng thử lại."); }
    finally { setBusy(false); }
  }

  return <section aria-labelledby="profile-avatar-title" aria-busy={busy} className="mb-5 grid grid-cols-[5rem_minmax(0,1fr)] items-start gap-4 border-b border-[var(--line)] pb-5 sm:grid-cols-[6rem_minmax(0,1fr)] sm:items-center sm:gap-5">
    <div className="relative grid aspect-[256/332] place-items-center overflow-hidden rounded-md border border-[var(--line)] bg-[#272022]">
      {pixels
        ? <canvas ref={drawAvatar} width={width} height={height} role="img" aria-label={draft ? "Ảnh đại diện xem trước" : "Ảnh đại diện"} className="block h-full w-full" />
        : <span role="img" aria-label="Ảnh đại diện mặc định" className="text-2xl font-semibold text-[#e8cfca]">{displayName.trim().slice(0, 1).toLocaleUpperCase() || "?"}</span>}
    </div>
    <div className="min-w-0">
      <h2 id="profile-avatar-title" className="break-words text-base font-semibold text-white">{displayName}</h2>
      <p className="muted mt-1 text-sm">{draft ? "Ảnh xem trước" : "Ảnh đại diện"}</p>
      <div className="mt-3 flex flex-wrap gap-2">
        <input ref={fileInput} type="file" accept="image/png,image/jpeg,image/webp" hidden disabled={busy}
          onChange={event => { void choose(event.target.files?.[0]); event.target.value = ""; }} />
        {draft
          ? <button type="button" className="button" disabled={busy} onClick={() => void change("PUT")}>Lưu ảnh</button>
          : <button type="button" className="button button-secondary" disabled={busy} onClick={() => fileInput.current?.click()}>Đổi ảnh</button>}
        {draft && <button type="button" className="button button-secondary" disabled={busy} onClick={() => { setDraft(""); setMessage(""); }}>Hủy</button>}
        {saved && !draft && <button type="button" className="button button-secondary" disabled={busy} onClick={() => void change("DELETE")}>Dùng ảnh mặc định</button>}
      </div>
      <p role="status" className="muted mt-2 text-xs">{message || (busy ? "Đang xử lý…" : draft ? "" : "PNG, JPG hoặc WebP · tối đa 5 MB")}</p>
    </div>
  </section>;
}
