"use client";

import Link from "next/link";
import { useState, type FormEvent } from "react";
import { FieldError, FieldErrorSummary, FormError, focusFormField, passwordByteLimit, passwordLengthMessage, type FieldErrors } from "./form-feedback";
import type { ApiResponse } from "@/lib/types/common";

const fields = [
  { name: "email", label: "Email", type: "email", autoComplete: "email", maxLength: 255 },
  { name: "username", label: "Tài khoản", type: "text", autoComplete: "username", maxLength: 100 },
  { name: "password", label: "Mật khẩu", type: "password", autoComplete: "new-password", minLength: 6 },
  { name: "confirmPassword", label: "Xác nhận mật khẩu", type: "password", autoComplete: "new-password" },
];

export function RegisterForm({ loginHref }: { loginHref: string }) {
  const [loading, setLoading] = useState(false);
  const [success, setSuccess] = useState(false);
  const [error, setError] = useState("");
  const [issues, setIssues] = useState<FieldErrors>({});

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (loading) return;
    const form = event.currentTarget;
    setError("");
    const values = new FormData(form);
    const email = String(values.get("email") ?? "").trim();
    const username = String(values.get("username") ?? "").trim();
    const password = String(values.get("password") ?? "");
    const confirmPassword = String(values.get("confirmPassword") ?? "");
    const invalid: FieldErrors = {};
    const emailInput = form.elements.namedItem("email");
    if (!email) invalid.email = "Nhập địa chỉ email.";
    else if (email.length > 255 || (emailInput instanceof HTMLInputElement && emailInput.validity.typeMismatch)) {
      invalid.email = "Nhập địa chỉ email hợp lệ.";
    }
    if (!username) invalid.username = "Nhập tên tài khoản.";
    else if (username.length > 100) invalid.username = "Tên tài khoản tối đa 100 ký tự.";
    if (!password.trim()) invalid.password = "Nhập mật khẩu.";
    else if (password.length < 6) invalid.password = "Mật khẩu cần ít nhất 6 ký tự.";
    else if (new TextEncoder().encode(password).length > passwordByteLimit) invalid.password = passwordLengthMessage;
    if (!confirmPassword.trim()) invalid.confirmPassword = "Nhập lại mật khẩu.";
    else if (password !== confirmPassword) invalid.confirmPassword = "Mật khẩu xác nhận không khớp.";
    setIssues(invalid);
    const first = Object.keys(invalid)[0];
    if (first) { focusFormField(form, first); return; }
    setLoading(true);

    try {
      const response = await fetch("/api/auth/register", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ email, username, password, confirmPassword }),
      });
      const payload = await response.json() as ApiResponse<unknown>;
      if (!response.ok || !payload.success) {
        const fieldErrors: Record<string, [string, string]> = {
          EMAIL_ALREADY_EXISTS: ["email", "Email này đã được sử dụng."],
          USERNAME_ALREADY_EXISTS: ["username", "Tên tài khoản này đã được sử dụng."],
          PASSWORD_CONFIRMATION_MISMATCH: ["confirmPassword", "Mật khẩu xác nhận không khớp."],
          PASSWORD_TOO_LONG: ["password", passwordLengthMessage],
        };
        const fieldError = fieldErrors[payload.errorCode ?? ""];
        if (fieldError) {
          const [name, message] = fieldError;
          setIssues({ [name]: message });
          focusFormField(form, name);
        } else {
          setError("Chưa thể đăng ký tài khoản. Kiểm tra thông tin và thử lại.");
        }
        return;
      }
      setSuccess(true);
    } catch {
      setError("Không thể kết nối hệ thống. Vui lòng thử lại.");
    } finally { setLoading(false); }
  }

  if (success) return <div className="mt-6 grid gap-4">
    <p role="status" className="text-emerald-300">Đăng ký thành công. Bạn có thể đăng nhập bằng tài khoản vừa tạo.</p>
    <Link className="button text-center" href={loginHref}>Đăng nhập</Link>
  </div>;

  return <form method="post" onSubmit={submit} noValidate aria-busy={loading} className="auth-form mt-6 grid gap-4"
    onChange={event => {
      if (!(event.target instanceof HTMLInputElement)) return;
      const name = event.target.name;
      setIssues(current => ({ ...current, [name]: "", ...(name === "password" ? { confirmPassword: "" } : {}) }));
      if (error) setError("");
    }}>
    <fieldset disabled={loading} className="grid min-w-0 gap-4">
      {fields.map(({ name, label, ...input }) => <div className="grid gap-2 text-sm" key={name}>
        <label htmlFor={"register-" + name}>{label}</label>
        <input {...input} id={"register-" + name} className="input" name={name} required
          autoCapitalize={input.type === "password" ? undefined : "none"} spellCheck={false}
          aria-invalid={Boolean(issues[name])}
          aria-describedby={issues[name] ? "register-" + name + "-error" : name === "password" ? "register-password-help" : undefined} />
        {name === "password" && !issues[name] && <p id="register-password-help" className="muted text-xs">Tối thiểu 6 ký tự.</p>}
        <FieldError id={"register-" + name + "-error"} message={issues[name]} />
      </div>)}
    </fieldset>
    <FieldErrorSummary count={Object.values(issues).filter(Boolean).length} />
    <FormError message={error} />
    <button className="button" type="submit" disabled={loading}>{loading ? "Đang đăng ký…" : "Đăng ký"}</button>
    <Link className="text-center text-sm text-[#f0c1b8] underline underline-offset-4" href={loginHref}>Quay lại đăng nhập</Link>
  </form>;
}
