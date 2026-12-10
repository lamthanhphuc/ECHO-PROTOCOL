import Link from "next/link";
import { TransactionTabs } from "@/components/admin/transaction-navigation";
import { notFound } from "next/navigation";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import { PageHeader } from "@/components/ui/panel";
import { WalletReceipt } from "@/components/player/wallet-receipt";
import type { SearchParams } from "@/lib/types/common";
import { listReturnHref, param, queryString } from "@/lib/utils/format";

const path = "/admin/wallet-transactions";

export default async function AdminWalletReceiptPage({ params, searchParams }: {
  params: Promise<{ transactionId: string }>;
  searchParams: Promise<SearchParams>;
}) {
  const [{ transactionId }, query] = await Promise.all([params, searchParams]);
  const detail = await adminApi.walletTransaction(transactionId).catch((error: unknown) => {
    if (error instanceof BackendApiError && error.status === 404) notFound();
    throw error;
  });
  const from = param(query.from);
  const paymentPath = detail.payment && "/admin/payments/" + detail.payment.paymentOrderId;
  const fromPayment = paymentPath && (from === paymentPath || listReturnHref(paymentPath, from) !== paymentPath);
  const purchasesPath = "/admin/purchases";
  const fromPurchases = detail.entry.purchase && (from === purchasesPath || listReturnHref(purchasesPath, from) !== purchasesPath);
  const backHref = fromPayment || fromPurchases ? from : from
    ? listReturnHref(path, from) : path + queryString({ userId: detail.entry.userId });
  return <>
    <Link className="admin-link mb-4 inline-block" href={backHref}>
      ← {fromPayment ? "Chi tiết đơn thanh toán" : fromPurchases ? "Mua vật phẩm" : "Cộng và trừ Credits"}
    </Link>
    <PageHeader title={fromPurchases ? "Chi tiết lượt mua" : "Chi tiết giao dịch"} />
    <TransactionTabs active={fromPurchases ? purchasesPath : path} />
    <WalletReceipt detail={detail} admin />
  </>;
}
