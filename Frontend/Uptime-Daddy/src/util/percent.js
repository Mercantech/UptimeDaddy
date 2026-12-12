export function percent(value) {
  if (value == null || !Number.isFinite(value)) return "—";
  return value.toLocaleString("da-DK", { minimumFractionDigits: 2, maximumFractionDigits: 2 }) + " %";
}
