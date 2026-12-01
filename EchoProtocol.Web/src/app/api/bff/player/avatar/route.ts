import { NextResponse } from "next/server";
import { routeErrorResponse, routeSuccessResponse } from "@/lib/api/route-response";
import { playerApi } from "@/lib/api/server-api";

const encodedPixelLength = Math.ceil(256 * 332 * 3 / 3) * 4;

function sameOrigin(request: Request) {
  return request.headers.get("origin") === (process.env.WEB_PUBLIC_ORIGIN ?? new URL(request.url).origin);
}

export async function GET() {
  try { return routeSuccessResponse(await playerApi.avatar()); }
  catch (error) { return routeErrorResponse(error); }
}

export async function PUT(request: Request) {
  if (!sameOrigin(request)) return new NextResponse(null, { status: 403 });
  try {
    const { pixels } = await request.json();
    if (typeof pixels !== "string" || pixels.length !== encodedPixelLength) return new NextResponse(null, { status: 400 });
    return routeSuccessResponse(await playerApi.updateAvatar(pixels));
  } catch (error) { return routeErrorResponse(error); }
}

export async function DELETE(request: Request) {
  if (!sameOrigin(request)) return new NextResponse(null, { status: 403 });
  try { return routeSuccessResponse(await playerApi.deleteAvatar()); }
  catch (error) { return routeErrorResponse(error); }
}
