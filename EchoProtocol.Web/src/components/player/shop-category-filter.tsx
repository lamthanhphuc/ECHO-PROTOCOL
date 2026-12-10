"use client";

import { useOptimistic, useTransition } from "react";
import { useRouter } from "next/navigation";
import { catalogCategories } from "@/lib/types/commerce";

export function ShopCategoryFilter({ category }: { category: string }) {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [selection, setSelection] = useOptimistic(category);

  return <select className="input w-full min-w-0 sm:w-auto" aria-label="Loại vật phẩm"
    aria-busy={pending} value={selection} onChange={(event) => {
      const next = event.target.value;
      startTransition(() => {
        setSelection(next);
        router.push(next ? "/shop?category=" + encodeURIComponent(next) : "/shop", { scroll: false });
      });
    }}>
    <option value="">Tất cả loại</option>
    {Object.entries(catalogCategories).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
  </select>;
}
