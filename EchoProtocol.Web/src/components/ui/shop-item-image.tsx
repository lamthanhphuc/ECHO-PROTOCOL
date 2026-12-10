import Image from "next/image";

export function ShopItemImage({ itemId, name, large = false, version }: {
  itemId: string; name: string; large?: boolean; version?: number;
}) {
  const src = "/shop-images/" + encodeURIComponent(itemId) + (version ? "?v=" + version : "");
  return <Image src={src} alt={name} width={large ? 480 : 56} height={large ? 320 : 56} unoptimized
    className={large ? "h-48 w-full rounded-md bg-black/20 object-contain p-2" : "size-14 shrink-0 rounded border border-[var(--line)] bg-black/20 object-contain p-0.5"} />;
}
