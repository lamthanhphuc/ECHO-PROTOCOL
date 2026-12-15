"use client";

import { useState } from "react";
import { formatAdminDate } from "@/lib/utils/format";

type SaveResponse = {
  success: boolean;
  message?: string;
  data?: { words: string[]; updatedAtUtc: string };
};

function gameWordKey(word: string) {
  return word.trim().toLocaleLowerCase("vi").normalize("NFKD").replace(/[\p{Cf}\p{Mn}]/gu, "").replaceAll("đ", "d");
}

export function ChatWordsForm({ initialWords, updatedAtUtc }: { initialWords: string[]; updatedAtUtc: string | null }) {
  const [savedWords, setSavedWords] = useState(initialWords);
  const [words, setWords] = useState(initialWords);
  const [newWord, setNewWord] = useState("");
  const [query, setQuery] = useState("");
  const [savedAt, setSavedAt] = useState(updatedAtUtc);
  const [status, setStatus] = useState("");
  const [error, setError] = useState(false);
  const [saving, setSaving] = useState(false);

  const wordKey = (word: string) => word.toLocaleLowerCase("vi");
  const savedKeys = new Set(savedWords.map(wordKey));
  const currentKeys = new Set(words.map(wordKey));
  const added = words.filter(word => !savedKeys.has(wordKey(word))).length;
  const removed = savedWords.filter(word => !currentKeys.has(wordKey(word)));
  const changeCount = added + removed.length;
  const gameKeys = new Map<string, number>();
  for (const word of words) {
    const key = gameWordKey(word);
    gameKeys.set(key, (gameKeys.get(key) ?? 0) + 1);
  }
  const stillBlocked = removed.filter(word => gameKeys.has(gameWordKey(word)));
  const changed = changeCount > 0;
  const filter = gameWordKey(query);
  const visibleWords = [...words].reverse().filter(word => gameWordKey(word).includes(filter));

  function addWord(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const word = newWord.trim().normalize("NFC");
    if (!word || word.length > 50 || !/[\p{L}\p{N}]/u.test(word) || /[\p{C}]/u.test(word)) {
      setStatus("Nhập từ hoặc cụm từ hợp lệ, tối đa 50 ký tự.");
      setError(true);
      return;
    }
    if (words.length >= 256) {
      setStatus("Danh sách đã đạt giới hạn 256 mục.");
      setError(true);
      return;
    }
    if (words.some((item) => item.toLocaleLowerCase("vi") === word.toLocaleLowerCase("vi"))) {
      setStatus("Mục này đã có trong danh sách.");
      setError(true);
      return;
    }
    setWords([...words, word]);
    setNewWord("");
    setQuery(word);
    setStatus("");
    setError(false);
  }

  async function save() {
    if (!changed || saving) return;
    setSaving(true);
    setStatus("");
    try {
      const response = await fetch("/api/bff/admin/chat-words", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ words, expectedUpdatedAtUtc: savedAt }),
      });
      if (response.status === 409) throw new Error("Danh sách đã thay đổi. Bản nháp vẫn còn ở đây. Sao chép thay đổi trước khi tải lại trang.");
      const result = await response.json() as SaveResponse;
      if (!response.ok || !result.success || !result.data) throw new Error("Không thể lưu danh sách.");
      setWords(result.data.words);
      setSavedWords(result.data.words);
      setSavedAt(result.data.updatedAtUtc);
      setStatus("Đã lưu. Game đang chạy sẽ tải lại trong khoảng 60 giây.");
      setError(false);
    } catch (cause) {
      setStatus(cause instanceof Error ? cause.message : "Không thể lưu danh sách.");
      setError(true);
    } finally {
      setSaving(false);
    }
  }

  return <div className="space-y-4">
    <div className="flex flex-wrap items-center justify-between gap-3 border-b border-[var(--line)] pb-4">
      <div>
        <h2 className="text-lg font-semibold text-white">Danh sách đang chặn</h2>
        <p className="mt-1 text-sm text-zinc-300">{savedWords.length}/256 mục đang chặn trong phòng chờ và trận đấu</p>
      </div>
      <span role="status" className={`rounded px-3 py-1 text-sm font-medium ${changed ? "bg-amber-900/50 text-amber-200" : "bg-emerald-900/40 text-emerald-200"}`}>
        {changed ? `${changeCount} thay đổi chưa lưu · Thêm ${added} · Gỡ ${removed.length}` : savedAt ? "Đã lưu" : "Danh sách mặc định"}
      </span>
    </div>

    <form onSubmit={addWord} className="space-y-2">
      <label htmlFor="new-chat-word" className="block text-sm font-medium text-white">Thêm từ hoặc cụm từ</label>
      <div className="flex flex-col gap-2 sm:flex-row">
        <input id="new-chat-word" value={newWord} onChange={(event) => setNewWord(event.target.value)}
          maxLength={50} disabled={saving} placeholder="Ví dụ: cụm từ cần chặn"
          className="input min-w-0 flex-1" />
        <button type="submit" disabled={saving || !newWord.trim().normalize("NFC")} className="button button-secondary">Thêm vào danh sách</button>
      </div>
      <p className="text-xs text-zinc-300">Tối đa 50 ký tự. Game bỏ dấu và không phân biệt chữ hoa, chữ thường.</p>
    </form>

    <div className="space-y-3">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div className="min-w-0 flex-1 sm:max-w-sm">
          <label htmlFor="search-chat-word" className="mb-1 block text-sm font-medium text-white">Tìm trong danh sách</label>
          <input id="search-chat-word" value={query} onChange={(event) => setQuery(event.target.value)}
            placeholder="Nhập từ cần tìm" className="input" />
        </div>
        <p className="text-sm text-zinc-300">Hiển thị {visibleWords.length}/{words.length} mục</p>
      </div>
      {visibleWords.length ? <ul className="max-h-[32rem] overflow-y-auto rounded border border-[var(--line)] divide-y divide-[var(--line)]">
        {visibleWords.map((word, index) => <li key={`${word}-${index}`} className="flex items-center justify-between gap-4 px-3 py-2 hover:bg-white/5">
          <span className="min-w-0 break-words text-sm text-zinc-100">{word}
            {(gameKeys.get(gameWordKey(word)) ?? 0) > 1 &&
              <span className="block text-xs text-amber-300">Trùng với mục khác khi bỏ dấu</span>}
          </span>
          <button type="button" disabled={saving} onClick={() => { setWords(words.filter((item) => item !== word)); setStatus(""); }}
            aria-label={`Gỡ mục ${word}`} className="shrink-0 rounded px-2 py-1 text-sm text-red-300 hover:bg-red-950/50 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-red-500 disabled:opacity-50">
            Gỡ mục
          </button>
        </li>)}
      </ul> : <p className="rounded border border-dashed border-zinc-700 px-4 py-6 text-sm text-zinc-300">
        {query ? "Không tìm thấy mục nào. Hãy thử từ khóa khác." : "Danh sách trống. Thêm từ hoặc cụm từ ở phía trên."}
      </p>}
    </div>

    {stillBlocked.length > 0 && <p role="status" className="break-words text-sm text-amber-300">
      Sau khi lưu, game vẫn chặn “{stillBlocked.join("”, “")}” vì danh sách còn mục tương đương.
    </p>}
    {!words.length && <p className="text-sm text-amber-300">Lưu danh sách trống sẽ tắt bộ lọc từ cấm sau khi game tải lại cấu hình.</p>}
    <div className="flex flex-wrap items-center gap-3 border-t border-zinc-700 pt-4">
      <button type="button" onClick={save} disabled={!changed || saving} className="button button-primary">
        {saving ? "Đang lưu..." : "Lưu thay đổi"}
      </button>
      <button type="button" onClick={() => { setWords(savedWords); setNewWord(""); setQuery(""); setStatus(""); setError(false); }} disabled={!changed || saving}
        className="button button-secondary">Hủy thay đổi</button>
      {savedAt && <span className="text-xs text-zinc-300">Lưu lần cuối lúc {formatAdminDate(savedAt)}</span>}
    </div>
    <p role="status" aria-live="polite" className={`text-sm ${error ? "text-red-300" : "text-emerald-200"}`}>{status}</p>
  </div>;
}
