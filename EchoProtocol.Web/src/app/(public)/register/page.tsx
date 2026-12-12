import { redirect } from "next/navigation";
import { getSession } from "@/lib/auth/session";
import { withPlayerReturn } from "@/lib/auth/player-return";
import { param } from "@/lib/utils/format";
import type { SearchParams } from "@/lib/types/common";
import { RegisterForm } from "@/components/auth/register-form";

export const metadata = { title: "Đăng ký" };

export default async function RegisterPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const query = await searchParams;
  const session = await getSession();
  if (session) redirect(session.role === "ADMIN" ? "/admin" : "/dashboard");

  return (
    <main className="login-stage mx-auto flex min-h-screen w-full items-center justify-center px-4 pb-8 pt-14 sm:px-6">
      <section className="panel login-card w-full max-w-[460px] rounded-sm p-5 shadow-[0_24px_90px_rgba(0,0,0,.55)] md:p-10">
        <h1 className="page-title text-3xl text-[#f5eee6]">Đăng ký</h1>
        <RegisterForm loginHref={withPlayerReturn("/login", param(query.next))} />
      </section>
    </main>
  );
}
