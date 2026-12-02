import { redirect } from "next/navigation";
import { requireSession } from "@/lib/auth/session";
import { agreementStatus } from "@/lib/auth/agreements";
import { backendRequest } from "@/lib/api/backend-client";
import { AgreementForm, type AgreementDocuments } from "@/components/auth/agreement-form";

export default async function AgreementsPage() {
  await requireSession("PLAYER");
  const status = await agreementStatus();
  if (status.accepted) redirect("/dashboard");
  const documents = await backendRequest<AgreementDocuments>("/api/agreements/documents");
  return <main className="mx-auto max-w-3xl px-6 py-12">
    <h1 className="page-title text-3xl">Chính sách và xác nhận</h1>
    <AgreementForm documents={documents} />
  </main>;
}
