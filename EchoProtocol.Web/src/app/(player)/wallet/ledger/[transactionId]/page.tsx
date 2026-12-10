import Link from "next/link";
import { notFound } from "next/navigation";
import { playerApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import { PageHeader } from "@/components/ui/panel";
import { WalletReceipt } from "@/components/player/wallet-receipt";
import type { SearchParams } from "@/lib/types/common";
import { listReturnHref } from "@/lib/utils/format";

export default async function WalletReceiptPage({ params, searchParams }: {
  params: Promise<{ transactionId: string }>;
  searchParams: Promise<SearchParams>;
}) {
  const [{ transactionId }, query] = await Promise.all([params, searchParams]);
  const detail = await playerApi.walletTransaction(transactionId).catch((error: unknown) => {
    if (error instanceof BackendApiError && error.status === 404) notFound();
    throw error;
  });
  return <>
    <Link className="admin-link mb-4 inline-block" href={listReturnHref("/wallet/ledger", query.from)}>← Biến động số dư</Link>
    <PageHeader title="Chi tiết giao dịch" />
    <div className="max-w-3xl"><WalletReceipt detail={detail} /></div>
  </>;
}
