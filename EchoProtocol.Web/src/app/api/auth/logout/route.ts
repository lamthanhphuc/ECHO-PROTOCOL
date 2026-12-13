import { sameOrigin } from "@/lib/api/origin";
import { NextResponse } from "next/server";
import { sessionCookieName } from "@/lib/auth/session";

export async function POST(request: Request): Promise<NextResponse> {
  if (!sameOrigin(request)) return NextResponse.json({ success: false, errorCode: "FORBIDDEN" }, { status: 403 });
  const response = new NextResponse(null, { status: 303, headers: { Location: "/login" } });
  response.cookies.set(sessionCookieName, "", {
    httpOnly: true,
    secure: process.env.NODE_ENV === "production",
    sameSite: "lax",
    path: "/",
    maxAge: 0,
  });
  return response;
}
