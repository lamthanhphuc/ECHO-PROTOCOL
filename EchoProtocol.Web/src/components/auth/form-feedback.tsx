export type FieldErrors = Record<string, string>;

export function focusFormField(form: HTMLFormElement, name: string) {
  requestAnimationFrame(() => {
    const input = form.elements.namedItem(name);
    if (input instanceof HTMLInputElement) input.focus();
  });
}

export function FieldError({ id, message }: { id: string; message?: string }) {
  return message ? <p id={id} className="text-sm text-rose-300">{message}</p> : null;
}

export function FieldErrorSummary({ count }: { count: number }) {
  return <p role="status" className="sr-only">{count > 0 && "Có " + count + " mục cần kiểm tra."}</p>;
}

export function FormError({ message }: { message: string }) {
  return message ? <p role="alert" className="rounded border border-rose-800 bg-rose-950/30 p-3 text-sm text-rose-200">{message}</p> : null;
}

export const passwordByteLimit = 72;
export const passwordLengthMessage = "Mật khẩu vượt quá 72 byte. Hãy rút ngắn mật khẩu.";
