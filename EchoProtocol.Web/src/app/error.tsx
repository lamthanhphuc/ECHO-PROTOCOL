"use client";

export default function GlobalError({ retry }: { retry: () => void }) {
  return <div className="mx-auto flex min-h-[55vh] max-w-2xl items-center p-6"><section className="panel w-full rounded-lg border-rose-950 p-6">
    <p className="text-sm font-semibold text-rose-300">Đã xảy ra lỗi</p><h1 className="mt-2 text-2xl text-white">Không thể tải dữ liệu</h1>
    <p className="muted mt-3 text-sm">Dữ liệu tạm thời chưa tải được. Hãy thử lại trong giây lát.</p>
    <button className="button mt-5" type="button" onClick={retry}>Thử lại</button>
  </section></div>;
}
