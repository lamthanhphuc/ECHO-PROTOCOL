export function sameOrigin(request: Request): boolean {
  const expected = process.env.WEB_PUBLIC_ORIGIN ||
    (process.env.NODE_ENV === "development" ? new URL(request.url).origin : undefined);
  return Boolean(expected && expected !== "null" && request.headers.get("origin") === expected);
}
