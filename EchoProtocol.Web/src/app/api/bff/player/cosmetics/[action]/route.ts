import { sameOrigin } from "@/lib/api/origin";
import { NextResponse } from "next/server";
import { routeErrorResponse, routeSuccessResponse } from "@/lib/api/route-response";
import { playerRouteApi } from "@/lib/api/server-api";

export async function POST(request: Request, context: { params: Promise<{ action: string }> }) {
  if (!sameOrigin(request)) return NextResponse.json({ success: false, message: "Origin không hợp lệ" }, { status: 403 });
  try {
    const { action } = await context.params;
    if (action === "reconcile") return routeSuccessResponse(await playerRouteApi.reconcileCosmetics());
    if (action === "equip") return routeSuccessResponse(await playerRouteApi.equipCosmetic(await request.json()));
    return NextResponse.json({ success: false }, { status: 404 });
  } catch (error) { return routeErrorResponse(error); }
}
