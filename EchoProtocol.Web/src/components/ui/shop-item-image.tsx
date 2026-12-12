import Image from "next/image";

const updatedToolImages = new Set([
  "12000000-0000-0000-0000-000000000002",
  "12000000-0000-0000-0000-000000000004",
  "12000000-0000-0000-0000-000000000006",
]);

export function ShopItemImage({ itemId, name, large = false, version }: {
  itemId?: string | null; name: string; large?: boolean; version?: number;
}) {
  const query = new URLSearchParams();
  if (itemId && updatedToolImages.has(itemId.toLowerCase())) query.set("asset", "tool-thumbnail");
  if (version) query.set("v", String(version));
  const src = itemId
    ? "/shop-images/" + encodeURIComponent(itemId) + (query.size ? "?" + query.toString() : "")
    : "/media/shop/placeholder.webp";
  return <Image src={src} alt={name} width={large ? 480 : 56} height={large ? 320 : 56} unoptimized
    style={{ colorScheme: "only dark" }}
    className={large ? "h-48 w-full rounded-md bg-black/20 object-contain p-2" : "size-14 shrink-0 rounded border border-[var(--line)] bg-black/20 object-contain p-0.5"} />;
}
