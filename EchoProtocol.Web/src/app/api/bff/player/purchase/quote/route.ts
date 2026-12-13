import { NextResponse } from "next/server";
import { backendRequest } from "@/lib/api/backend-client";
import { routeErrorResponse, routeSuccessResponse } from "@/lib/api/route-response";
import { getAccessToken, getSession } from "@/lib/auth/session";
import type { CatalogItem, CommercePage } from "@/lib/types/commerce";

export async function GET(request: Request) {
  if ((await getSession())?.role !== "PLAYER") return NextResponse.json({ success: false }, { status: 401 });
  const id = new URL(request.url).searchParams.get("itemId");
  if (!id || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id))
    return NextResponse.json({ success: false }, { status: 400 });
  try {
    const token = await getAccessToken();
    const [catalog, profile] = await Promise.all([
      backendRequest<CommercePage<CatalogItem>>("/api/shop/items?itemId=" + id, { token }),
      backendRequest<{ walletBalance: number }>("/api/player/me", { token }),
    ]);
    const item = catalog.items.find((candidate) => candidate.itemId === id);
    return item ? routeSuccessResponse({ ...item, walletBalance: profile.walletBalance }) : NextResponse.json({ success: false, errorCode: "SHOP_ITEM_INACTIVE" }, { status: 404 });
  } catch (error) { return routeErrorResponse(error); }
}
