"use client";

import { useState } from "react";

export function VersionFilter({ version, versions, build }: { version: string; versions: string[]; build: string }) {
  const [choice, setChoice] = useState(version);
  return <label className="grid min-w-40 gap-1 text-sm">Phiên bản
    <select name="version" aria-label="Phiên bản" className="input" value={choice} onChange={event => setChoice(event.target.value)}>
      <option value="">Tất cả phiên bản</option>
      {version && !versions.includes(version) && <option value={version}>{version}</option>}
      {versions.map(item => <option key={item} value={item}>{item}</option>)}
    </select>
    {build && choice === version && <input type="hidden" name="build" value={build} />}
  </label>;
}
