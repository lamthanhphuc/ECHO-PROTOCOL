"use client";

import { useEffect, useId, useRef, type ReactNode } from "react";

export function AdminDialog({ title, onDismiss, busy, children }: {
  title: string; onDismiss: () => void; busy?: boolean; children: ReactNode;
}) {
  const id = useId();
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;
    const trigger = document.activeElement;
    dialog.showModal();
    return () => {
      dialog.close();
      if (trigger instanceof HTMLElement && trigger.isConnected) trigger.focus({ preventScroll: true });
    };
  }, []);

  return <dialog ref={ref} aria-labelledby={id}
    onCancel={event => { event.preventDefault(); if (!busy) onDismiss(); }}
    className="panel fixed inset-0 m-auto max-h-[calc(100dvh-2rem)] w-[min(36rem,calc(100%-2rem))] overflow-y-auto rounded-lg p-4 text-[var(--text)] backdrop:bg-black/75 sm:p-6">
    <div className="mb-4 flex items-start justify-between gap-4">
      <h2 id={id} className="admin-section-title">{title}</h2>
      <button type="button" className="admin-link shrink-0 text-sm" disabled={busy} onClick={onDismiss}>Đóng</button>
    </div>
    {children}
  </dialog>;
}
