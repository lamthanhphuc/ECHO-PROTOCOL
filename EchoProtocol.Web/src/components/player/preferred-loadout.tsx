"use client";

import { useRouter } from "next/navigation";
import { useState, type FormEvent } from "react";
import type { InventoryItem, PreferredLoadout as Loadout } from "@/lib/types/commerce";

export function PreferredLoadout({ items, loadout }: { items: InventoryItem[]; loadout: Loadout }) {
  const router = useRouter();
  const [characterId, setCharacter] = useState(loadout.character?.itemId ?? "");
  const [outfitId, setOutfit] = useState(loadout.outfit?.itemId ?? "");
  const [petId, setPet] = useState(loadout.pet?.itemId ?? "");
  const [petSkinId, setPetSkin] = useState(loadout.petSkin?.itemId ?? "");
  const [teamToolId, setTeamTool] = useState(loadout.teamTools.find((item) => item.slotId === "TEAM_TOOL_1")?.itemId ?? "");
  const [revision, setRevision] = useState(loadout.revision);
  const [busy, setBusy] = useState(false);
  const [conflict, setConflict] = useState(false);
  const [message, setMessage] = useState("");

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || conflict) return;
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/player/loadout", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          expectedRevision: revision, characterId: characterId || null, outfitId: outfitId || null,
          petId: petId || null, petSkinId: petSkinId || null, teamToolId: teamToolId || null,
        }),
      });
      const result = await response.json();
      if (result.success && response.ok) {
        setRevision(result.data.revision);
        setMessage("Đã lưu. Game sẽ đọc trang bị khi vào phòng chờ tiếp theo.");
      } else if (result.errorCode === "LOADOUT_CONFLICT") {
        setConflict(true);
        setMessage("Trang bị vừa đổi trên thiết bị khác. Tải bản mới trước khi sửa.");
      } else {
        setMessage("Không lưu được trang bị. Kiểm tra quyền sở hữu rồi thử lại.");
      }
    } catch {
      setMessage("Mất kết nối. Vui lòng thử lại.");
    } finally { setBusy(false); }
  }

  function field(label: string, value: string, empty: string, options: InventoryItem[], select: (item: string) => void) {
    return <label className="admin-field">{label}
      <select className="input" value={value} onChange={(event) => select(event.target.value)}>
        <option value="">{empty}</option>
        {options.map((item) => <option key={item.itemId} value={item.itemId}>{item.itemName}</option>)}
      </select>
    </label>;
  }

  return <form onSubmit={save}>
    <h2 className="mb-3 text-xl font-semibold">Trang bị ưu tiên</h2>
    <fieldset className="grid gap-3 sm:grid-cols-2" disabled={busy || conflict}>
      {field("Nhân vật", characterId, "Astronaut", items.filter((x) => x.category === "CHARACTER"), (id) => { setCharacter(id); setOutfit(""); })}
      {field("Trang phục", outfitId, "Mặc định", items.filter((x) => x.category === "CHARACTER_OUTFIT" && (x.parentItemId ?? "") === characterId), setOutfit)}
      {field("Thú cưng", petId, "Không mang", items.filter((x) => x.category === "PET"), (id) => { setPet(id); setPetSkin(""); })}
      {field("Ngoại hình thú cưng", petSkinId, "Mặc định", items.filter((x) => x.category === "PET_SKIN" && x.parentItemId === petId), setPetSkin)}
      {field("Dụng cụ đội", teamToolId, "Không mang", items.filter((x) => x.category === "TEAM_TOOL"), setTeamTool)}
    </fieldset>
    {conflict ? <button className="button mt-4" type="button" onClick={() => router.refresh()}>Tải trang bị mới</button>
      : <button className="button mt-4" disabled={busy}>{busy ? "Đang lưu…" : "Lưu trang bị"}</button>}
    {message && <p className="mt-2 text-sm" role="status">{message}</p>}
  </form>;
}
