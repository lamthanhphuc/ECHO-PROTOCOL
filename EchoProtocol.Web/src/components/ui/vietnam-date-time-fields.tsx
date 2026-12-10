import { VietnamDateInput } from "@/components/ui/vietnam-date-input";

function options(count: number) {
  return Array.from({ length: count }, (_, value) => String(value).padStart(2, "0"));
}

const hours = options(24);
const minutes = options(60);

export function VietnamDateTimeFields({ name, label, value = "", required, error }: {
  name: string; label: string; value?: string; required?: boolean; error?: string;
}) {
  return <fieldset className="min-w-0">
    <legend className="mb-1 text-sm font-semibold">{label}</legend>
    <div className="grid grid-cols-[minmax(0,1fr)_minmax(0,1fr)] gap-2">
      <div className="col-span-2">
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
