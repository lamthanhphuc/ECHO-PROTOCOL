import { sameOrigin } from "@/lib/api/origin";
import { NextResponse } from "next/server";
import { routeErrorResponse, routeSuccessResponse } from "@/lib/api/route-response";
import { playerRouteApi } from "@/lib/api/server-api";

const encodedPixelLength = Math.ceil(256 * 332 * 3 / 3) * 4;

export async function GET() {
  try { return routeSuccessResponse(await playerRouteApi.avatar()); }
  catch (error) { return routeErrorResponse(error); }
}

export async function PUT(request: Request) {
  if (!sameOrigin(request)) return new NextResponse(null, { status: 403 });
  try {
    const { pixels } = await request.json();
    if (typeof pixels !== "string" || pixels.length !== encodedPixelLength) return new NextResponse(null, { status: 400 });
    return routeSuccessResponse(await playerRouteApi.updateAvatar(pixels));
  } catch (error) { return routeErrorResponse(error); }
}

export async function DELETE(request: Request) {
  if (!sameOrigin(request)) return new NextResponse(null, { status: 403 });
  try { return routeSuccessResponse(await playerRouteApi.deleteAvatar()); }
  catch (error) { return routeErrorResponse(error); }
}
