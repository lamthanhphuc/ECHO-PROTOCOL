import { VietnamDateInput } from "@/components/ui/vietnam-date-input";

function options(count: number) {
  return Array.from({ length: count }, (_, value) => String(value).padStart(2, "0"));
}

const hours = options(24);
const minutes = options(60);

export function VietnamDateTimeFields({ name, label, value = "", required, error, scheduleRow = false }: {
  name: string; label: string; value?: string; required?: boolean; error?: string; scheduleRow?: boolean;
}) {
  return <fieldset className={scheduleRow ? "min-w-0 rounded-lg border border-[var(--line)] bg-white/[0.025] px-3 pb-3" : "min-w-0"}>
    <legend className={scheduleRow ? "flex items-center gap-2 px-1 text-sm font-semibold" : "mb-1 text-sm font-semibold"}>
      {scheduleRow && <span aria-hidden="true" className="size-2 rounded-full border-2 border-[#ffa394]" />}
      {label}
    </legend>
    <div className={scheduleRow
      ? "mt-1 grid grid-cols-2 gap-x-3 gap-y-2 sm:grid-cols-[minmax(0,1fr)_5.5rem_5.5rem]"
      : "grid grid-cols-2 gap-2"}>
      <div className={scheduleRow ? "col-span-2 min-w-0 sm:col-span-1" : "col-span-2"}>
        <VietnamDateInput name={name + "Date"} label="Ngày" accessibleLabel={label + " · Ngày"}
          value={value.split("T")[0]} required={required} error={error} />
      </div>
      <label className="admin-field">Giờ<select className="input min-w-0" name={name + "Hour"}
        aria-label={label + " · Giờ"} defaultValue={value.slice(11, 13) || "00"}>
        {hours.map(hour => <option key={hour}>{hour}</option>)}
      </select></label>
      <label className="admin-field">Phút<select className="input min-w-0" name={name + "Minute"}
        aria-label={label + " · Phút"} defaultValue={value.slice(14, 16) || "00"}>
        {minutes.map(minute => <option key={minute}>{minute}</option>)}
      </select></label>
    </div>
  </fieldset>;
}
