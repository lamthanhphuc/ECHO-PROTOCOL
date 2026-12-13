"use client";

import { useCallback, useEffect, useRef, useTransition } from "react";
import { useRouter } from "next/navigation";

const changeKey = "echo.player.changed";
const cooldown = 3000;

export function notifyPlayerChange() {
  // Other tabs only need an invalidation signal. Never store account data.
  try { localStorage.setItem(changeKey, String(Date.now())); } catch { /* Focus still refreshes. */ }
}

export function usePlayerRefresh(watchAvailability = false) {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const next = useRef(0);
  const timer = useRef<number | undefined>(undefined);
  const refresh = useCallback(() => {
    window.clearTimeout(timer.current);
    timer.current = undefined;
    next.current = Date.now() + cooldown;
    startTransition(() => router.refresh());
  }, [router]);

  useEffect(() => {
    function schedule() {
      if (document.visibilityState !== "visible" || timer.current !== undefined) return;
      // Focus and visibilitychange often arrive together. Keep one trailing refresh.
      timer.current = window.setTimeout(() => {
        timer.current = undefined;
        if (document.visibilityState === "visible") refresh();
      }, Math.max(200, next.current - Date.now()));
    }
    function changed(event: StorageEvent) {
      if (event.key === changeKey) schedule();
    }
    function restored(event: PageTransitionEvent) {
      if (event.persisted) schedule();
    }
    window.addEventListener("pageshow", restored);
    window.addEventListener("focus", schedule);
    window.addEventListener("storage", changed);
    document.addEventListener("visibilitychange", schedule);
    const interval = watchAvailability ? window.setInterval(schedule, 15000) : undefined;
    return () => {
      window.removeEventListener("pageshow", restored);
      window.removeEventListener("focus", schedule);
      window.removeEventListener("storage", changed);
      document.removeEventListener("visibilitychange", schedule);
      window.clearInterval(interval);
      window.clearTimeout(timer.current);
      timer.current = undefined;
    };
  }, [refresh, watchAvailability]);
  return { pending, refresh };
}

export function PlayerRefresh() {
  const { pending, refresh } = usePlayerRefresh();
  return <button type="button" className="button button-secondary mb-4" disabled={pending}
    aria-busy={pending} onClick={refresh}>{pending ? "Đang cập nhật…" : "Cập nhật dữ liệu"}</button>;
}
