import { redirect } from "next/navigation";
import { getSession } from "@/lib/auth/session";
import { playerReturnPath, withPlayerReturn } from "@/lib/auth/player-return";
import { agreementStatus } from "@/lib/auth/agreements";
import { backendRequest } from "@/lib/api/backend-client";
import { AgreementForm, type AgreementDocuments } from "@/components/auth/agreement-form";

export default async function AgreementsPage({ searchParams }: { searchParams: Promise<{ next?: string | string[] }> }) {
  const { next } = await searchParams;
  const destination = playerReturnPath(typeof next === "string" ? next : null);
  const session = await getSession();
  if (!session) redirect(withPlayerReturn("/login", destination));
  if (session.role !== "PLAYER") redirect("/admin");
  const status = await agreementStatus();
  if (status.accepted) redirect(destination ?? "/dashboard");
  const documents = await backendRequest<AgreementDocuments>("/api/agreements/documents");
  return <main className="mx-auto max-w-3xl px-4 py-7 sm:px-6 sm:py-12">
    <h1 className="page-title text-3xl">Chính sách và xác nhận</h1>
    <AgreementForm documents={documents} destination={destination ?? "/dashboard"} />
  </main>;
}
