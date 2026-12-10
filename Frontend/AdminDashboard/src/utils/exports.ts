function spreadsheetCell(value: string | number) {
  const safe =
    typeof value === "string" && /^[\t\r\n ]*[=+\-@]/.test(value)
      ? "\x27" + value
      : String(value);
  return "\x22" + safe.replaceAll("\x22", "\x22\x22") + "\x22";
}

export function csv(name: string, rows: (string | number)[][]) {
  const blob = new Blob(
    [rows.map((row) => row.map(spreadsheetCell).join(",")).join("\r\n")],
    { type: "text/csv;charset=utf-8" },
  );
  const url = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = url;
  link.download = name + ".csv";
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}
