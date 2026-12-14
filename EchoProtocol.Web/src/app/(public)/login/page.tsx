import { redirect } from "next/navigation";
import Image from "next/image";
import { getSession } from "@/lib/auth/session";
import { withPlayerReturn } from "@/lib/auth/player-return";
import { param } from "@/lib/utils/format";
import type { SearchParams } from "@/lib/types/common";
import { LoginForm } from "@/components/auth/login-form";
import { LoginBackToHome } from "@/components/auth/login-back-to-home";

export const metadata = { title: "Đăng nhập" };

export default async function LoginPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const query = await searchParams;
  const expired = param(query.expired);
  const session = await getSession();
  if (session && expired !== "1") redirect(session.role === "ADMIN" ? "/admin" : "/dashboard");

  return (
    <main className="login-stage mx-auto grid min-h-screen w-full max-w-[1480px] items-center content-center gap-5 px-4 pb-8 pt-14 sm:px-6 lg:grid-cols-[1fr_460px] lg:gap-20 lg:px-16">
      <LoginBackToHome />
      <div className="w-full max-w-2xl justify-self-center text-center">
        <div className="flex justify-center">
          <h1 className="w-full max-w-[14rem] sm:max-w-[22rem] lg:max-w-[580px]">
            <Image
              src="/echo-title.png?v=2"
              alt="ECHO PROTOCOL"
              width={2048}
              height={754}
              className="block h-auto w-full"
              priority
            />
          </h1>
        </div>
        <div className="mx-auto mt-4 h-px lg:mt-8 w-32 bg-[#9f2b30]" />
      </div>

      <section className="panel login-card w-full rounded-sm p-5 shadow-[0_24px_90px_rgba(0,0,0,.55)] md:p-10">
        <h2 className="page-title text-3xl text-[#f5eee6]">Đăng nhập</h2>
        {query.logout === "local" && <p role="alert" className="muted mt-3 text-sm">
          Đã đăng xuất trên trình duyệt này. Máy chủ chưa xác nhận thu hồi phiên.
        </p>}
        {expired === "1" && (
          <p className="muted mt-3 text-sm leading-relaxed">
            Phiên đăng nhập đã hết hạn. Đăng nhập lại để tiếp tục.
          </p>
        )}
        <LoginForm registerHref={withPlayerReturn("/register", param(query.next))} />
      </section>
    </main>
  );
}
