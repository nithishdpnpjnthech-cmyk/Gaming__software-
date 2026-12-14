import { ReceiptShare } from "./ReceiptShare";
import { BrandLogo } from "./BrandLogo";
import { useState } from "react";
import { Modal, money } from "./ui";
import "./receipt.css";
export interface Receipt {
  id: string;
  name: string;
  phone?: string;
  sessionId?: string;
  lines: { label: string; amount: number }[];
  subtotal: number;
  tax: number;
  taxPolicy?: string;
  discount: number;
  total: number;
  paidAmount?: number;
  remainingBalance?: number;
  invoiceStatus?: string;
  payments: { method: string; amount: number; paidAt?: number }[];
  time: number;
  station?: string;
}
function download(receipt: Receipt, business: string) {
  const asText = (n: number) => "INR " + n.toFixed(2);
  const lines = [
    business,
    receipt.id + (receipt.invoiceStatus ? " [" + receipt.invoiceStatus + "]" : ""),
    new Date(receipt.time).toLocaleString("en-IN"),
    "Player: " + receipt.name + (receipt.phone ? " (" + receipt.phone + ")" : ""),
    ...(receipt.station ? ["Station: " + receipt.station] : []),
    ...(receipt.sessionId ? ["Session: " + receipt.sessionId] : []),
    "",
    ...receipt.lines.map((line) => line.label + "   " + asText(line.amount)),
    "",
    "Subtotal: " + asText(receipt.subtotal),
    "Discount: " + asText(receipt.discount),
    "Tax" + (receipt.taxPolicy ? " (" + receipt.taxPolicy + ")" : "") + ": " + asText(receipt.tax),
    "Total: " + asText(receipt.total),
    ...(typeof receipt.paidAmount === "number" ? ["Amount Paid: " + asText(receipt.paidAmount)] : []),
    ...(typeof receipt.remainingBalance === "number"
      ? [(receipt.remainingBalance > 0 ? "Remaining Balance Due: " : "Outstanding Balance: ") + asText(receipt.remainingBalance)]
      : []),
    ...receipt.payments.map((p) => (p.amount < 0 ? "Refund - " : "") + p.method + ": " + asText(Math.abs(p.amount))),
  ];
  const escape = (value: string) =>
    value
      .normalize("NFKD")
      .replace(/[^\x20-\x7e]/g, "")
      .replace(/[()\\]/g, (c) => "\\" + c);
  const pages = Array.from({ length: Math.ceil(lines.length / 38) }, (_, i) =>
    lines.slice(i * 38, i * 38 + 38),
  );
  const objects = [
    "<< /Type /Catalog /Pages 2 0 R >>",
    "<< /Type /Pages /Kids [" +
      pages.map((_, i) => 4 + i * 2 + " 0 R").join(" ") +
      "] /Count " +
      pages.length +
      " >>",
    "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
  ];
  for (const [i, page] of pages.entries()) {
    const stream =
      "BT /F1 12 Tf 40 752 Td 17 TL " +
      page
        .map((line) => "(" + escape(line.slice(0, 85)) + ") Tj T*")
        .join("\n") +
      " ET\n";
    objects.push(
      "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 792] /Resources << /Font << /F1 3 0 R >> >> /Contents " +
        (5 + i * 2) +
        " 0 R >>",
      "<< /Length " + stream.length + " >>\nstream\n" + stream + "endstream",
    );
  }
  let pdf = "%PDF-1.4\n";
  const positions = objects.map((object, i) => {
    const offset = pdf.length;
    pdf += i + 1 + " 0 obj\n" + object + "\nendobj\n";
    return offset;
  });
  const xref = pdf.length;
  pdf +=
    "xref\n0 " +
    (positions.length + 1) +
    "\n0000000000 65535 f \n" +
    positions.map((p) => String(p).padStart(10, "0") + " 00000 n \n").join("") +
    "trailer\n<< /Size " +
    (positions.length + 1) +
    " /Root 1 0 R >>\nstartxref\n" +
    xref +
    "\n%%EOF\n";
  const url = URL.createObjectURL(new Blob([pdf], { type: "application/pdf" }));
  const link = document.createElement("a");
  link.href = url;
  link.download = receipt.id + ".pdf";
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}
export function ReceiptDialog({
  business,
  title,
  receipts,
  close,
}: {
  business: string;
  title?: string;
  receipts: Receipt[];
  close: () => void;
}) {
  const [page, setPage] = useState(0);
  const receipt = receipts[page];
  if (!receipt) return null;
  return (
    <Modal
      title={
        title ?? (receipts.length > 1 ? "Session receipts" : "Session receipt")
      }
      open
      onOpen={(open) => {
        if (!open) close();
      }}
      className="session-receipt-dialog"
    >
      <div className="session-receipt-print thermal-receipt stack">
        <BrandLogo showText />
        <h2>{business}</h2>
        <p>
          {receipt.id}
          {receipt.invoiceStatus ? ` · ${receipt.invoiceStatus}` : ""} · {new Date(receipt.time).toLocaleString("en-IN")}
        </p>
        <p>
          {receipt.name}
          {receipt.phone ? " · " + receipt.phone : ""}
          {receipt.station ? " · " + receipt.station : ""}
        </p>
        {receipt.sessionId && <p>Session: {receipt.sessionId}</p>}
        {receipt.lines.map((line, i) => (
          <div className="row spread" key={i}>
            <span>{line.label}</span>
            <span>{money(line.amount)}</span>
          </div>
        ))}
        {[
          ["Subtotal", receipt.subtotal],
          ["Discount", receipt.discount],
          [receipt.taxPolicy ? `Tax (${receipt.taxPolicy})` : "Tax", receipt.tax],
          ["Total", receipt.total],
        ].map(([label, amount]) => (
          <div className="row spread" key={String(label)}>
            <strong>{label}</strong>
            <span>{money(Number(amount))}</span>
          </div>
        ))}
        {typeof receipt.paidAmount === "number" && (
          <div className="row spread">
            <strong>Amount Paid</strong>
            <span>{money(receipt.paidAmount)}</span>
          </div>
        )}
        {typeof receipt.remainingBalance === "number" && (
          <div className="row spread">
            <strong>{receipt.remainingBalance > 0 ? "Remaining Balance Due" : "Outstanding Balance"}</strong>
            <span>{money(receipt.remainingBalance)}</span>
          </div>
        )}
        {receipt.payments.map((payment, i) => (
          <div className="row spread" key={i}>
            <span>
              {payment.amount < 0 ? "Refund · " : ""}
              {payment.method}
              {payment.paidAt ? ` · ${new Date(payment.paidAt).toLocaleString("en-IN")}` : ""}
            </span>
            <span>{money(Math.abs(payment.amount))}</span>
          </div>
        ))}
      </div>
      {receipts.length > 1 && (
        <div className="row spread">
          <button
            className="secondary"
            disabled={!page}
            onClick={() => setPage(page - 1)}
          >
            Previous
          </button>
          <small>
            {page + 1} of {receipts.length}
          </small>
          <button
            className="secondary"
            disabled={page === receipts.length - 1}
            onClick={() => setPage(page + 1)}
          >
            Next
          </button>
        </div>
      )}
      <div className="row">
        <button className="primary" onClick={() => window.print()}>
          Print
        </button>
        <ReceiptShare id={receipt.id} />
        <button
          className="secondary"
          onClick={() => download(receipt, business)}
        >
          Download PDF
        </button>
        <button className="secondary" onClick={close}>
          Skip
        </button>
      </div>
    </Modal>
  );
}
