"use client";

import { useRouter } from "next/navigation";
import { useTransition } from "react";

export function DashboardRefresh({ label = "Cập nhật số liệu" }: { label?: string }) {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  return <button type="button" className="button button-secondary" disabled={pending}
    onClick={() => startTransition(() => router.refresh())}>
    {pending ? "Đang cập nhật…" : label}
  </button>;
}
