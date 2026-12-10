import { useToasts } from "./store";

export function ReceiptShare({ id }: { id: string }) {
  const notify = useToasts((state) => state.notify);
  return (
    <>
      <button
        className="secondary"
        onClick={() => notify("Email share simulated for " + id)}
      >
        Share by email
      </button>
      <button
        className="secondary"
        onClick={() => notify("WhatsApp share simulated for " + id)}
      >
        Share by WhatsApp
      </button>
    </>
  );
}
