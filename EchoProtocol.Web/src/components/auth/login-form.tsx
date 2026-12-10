"use client";

import Link from "next/link";
import { useState, type FormEvent } from "react";
import { FieldError, FieldErrorSummary, FormError, focusFormField, passwordByteLimit, passwordLengthMessage, type FieldErrors } from "./form-feedback";
import { playerReturnPath } from "@/lib/auth/player-return";
import type { ApiResponse, UserRole } from "@/lib/types/common";

interface LoginResult { user: { role: UserRole }; expiresAt: string; }

export function LoginForm({ registerHref }: { registerHref: string }) {
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");
  const [fields, setFields] = useState<FieldErrors>({});
  const [showPassword, setShowPassword] = useState(false);
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (loading) return;
    const form = event.currentTarget;
    setError("");
    const values = new FormData(form);
    const username = String(values.get("username") ?? "").trim();
    const password = String(values.get("password") ?? "");
    const invalid: FieldErrors = {};
    if (!username) invalid.username = "Nhập tên đăng nhập.";
    if (!password.trim()) invalid.password = "Nhập mật khẩu.";
    else if (new TextEncoder().encode(password).length > passwordByteLimit) invalid.password = passwordLengthMessage;
    setFields(invalid);
    const first = Object.keys(invalid)[0];
    if (first) { focusFormField(form, first); return; }
    setLoading(true);
    try {
      const response = await fetch("/api/auth/login", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username, password }),
      });
      const payload = await response.json() as ApiResponse<LoginResult>;
      if (!response.ok || !payload.success || !payload.data) {
        if (payload.errorCode === "PASSWORD_TOO_LONG") {
          setFields({ password: passwordLengthMessage });
          focusFormField(form, "password");
        } else if (payload.errorCode === "INVALID_CREDENTIALS" || response.status === 401) {
          setError("Tên đăng nhập hoặc mật khẩu không đúng.");
        } else if (payload.errorCode === "ACCOUNT_LOCKED") {
          setError("Tài khoản đang bị khóa. Liên hệ hỗ trợ nếu cần mở khóa.");
        } else if (response.status === 429) {
          setError("Có quá nhiều lần đăng nhập. Vui lòng thử lại sau.");
        } else {
          setError("Chưa thể đăng nhập. Vui lòng thử lại.");
        }
        return;
      }
      const next = new URLSearchParams(window.location.search).get("next");
      const playerPath = playerReturnPath(next);
      const adminPath = next && /^\/admin(?:\/[^?#\\]*)?(?:\?[^#\\]*)?$/.test(next) ? next : "/admin";
      const destination = payload.data.user.role === "ADMIN" ? adminPath : playerPath ?? "/dashboard";
      window.history.replaceState(window.history.state, "", "/");
      window.location.assign(destination);
    } catch {
      setError("Không thể kết nối hệ thống. Vui lòng thử lại.");
    } finally { setLoading(false); }
  }
  return <form method="post" onSubmit={submit} noValidate aria-busy={loading} className="auth-form mt-6 grid gap-4"
    onChange={event => {
      if (!(event.target instanceof HTMLInputElement)) return;
      const name = event.target.name;
      setFields(current => current[name] ? { ...current, [name]: "" } : current);
      if (error) setError("");
    }}>
    <fieldset disabled={loading} className="grid min-w-0 gap-4">
      <div className="grid gap-2 text-sm">
        <label htmlFor="login-username">Tên đăng nhập</label>
        <input id="login-username" className="input" name="username" autoComplete="username"
          autoCapitalize="none" spellCheck={false} required aria-invalid={Boolean(fields.username)}
          aria-describedby={fields.username ? "login-username-error" : undefined} />
        <FieldError id="login-username-error" message={fields.username} />
      </div>

      <div className="grid gap-2 text-sm">
        <label htmlFor="login-password">Mật khẩu</label>
        <div className="relative">
          <input id="login-password" className="input" name="password" type={showPassword ? "text" : "password"}
            autoComplete="current-password" style={{ paddingRight: "3rem" }} required aria-invalid={Boolean(fields.password)}
            aria-describedby={fields.password ? "login-password-error" : undefined} />
          <button
            type="button"
            onClick={() => setShowPassword((value) => !value)}
            aria-label={showPassword ? "Ẩn mật khẩu" : "Hiện mật khẩu"}
            aria-pressed={showPassword}
            className="absolute inset-y-0 right-0 grid w-11 cursor-pointer place-items-center rounded text-[#cbb8b2] hover:text-white"
          >
            <svg
              xmlns="http://www.w3.org/2000/svg"
              width="20"
              height="20"
              viewBox="0 0 24 24"
              fill="none"
              stroke="currentColor"
              strokeWidth="1.8"
              strokeLinecap="round"
              strokeLinejoin="round"
              aria-hidden="true"
            >
              <path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12Z" />
              <circle cx="12" cy="12" r="3" />
              {showPassword && <path d="M4 4 20 20" />}
            </svg>
          </button>
        </div>
        <FieldError id="login-password-error" message={fields.password} />
      </div>
    </fieldset>
    <FieldErrorSummary count={Object.values(fields).filter(Boolean).length} />
    <FormError message={error} />
    <button className="button" type="submit" disabled={loading}>{loading ? "Đang đăng nhập…" : "Đăng nhập"}</button>
    <Link className="text-center text-sm text-[#f0c1b8] underline underline-offset-4" href={registerHref}>Đăng ký tài khoản</Link>
  </form>;
}
