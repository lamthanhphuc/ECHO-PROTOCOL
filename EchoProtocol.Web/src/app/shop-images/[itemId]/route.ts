import { readFile } from "node:fs/promises";
import { join } from "node:path";
import { backendRequest } from "@/lib/api/backend-client";

export async function GET(_request: Request, { params }: { params: Promise<{ itemId: string }> }) {
  const { itemId } = await params;
  if (!/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(itemId)) return new Response(null, { status: 404 });
  const id = itemId.toLowerCase();
  const uploaded = await backendRequest<{ image: string }>(`/api/shop/items/${id}/image`, { timeoutMs: 2000 })
    .catch(() => null);
  const directory = join(process.cwd(), "public", "media", "shop");
  const bytes = uploaded ? Buffer.from(uploaded.image, "base64")
    : await readFile(join(directory, id + ".webp")).catch(() => readFile(join(directory, "placeholder.webp")));
  return new Response(new Uint8Array(bytes), { headers: {
    "Content-Type": "image/webp", "Cache-Control": "public, max-age=0, must-revalidate", "X-Content-Type-Options": "nosniff",
  } });
}
