import { type ReactNode, type FormEvent } from "react";
import { Modal, formValues } from "../../../../shared-ui/src/ui";
export function RecordForm({
  title,
  close,
  busy,
  submit,
  children,
  label = "Save",
  disabled = false,
}: {
  title: string;
  close: () => void;
  busy: boolean;
  submit: (values: Record<string, FormDataEntryValue>) => void;
  children: ReactNode;
  label?: string;
  disabled?: boolean;
}) {
  const onSubmit = (event: FormEvent<HTMLFormElement>) =>
    submit(formValues(event));
  return (
    <Modal
      title={title}
      open
      onOpen={(open) => {
        if (!open) close();
      }}
    >
      <form className="stack" onSubmit={onSubmit}>
        {children}
        <div className="row">
          <button className="primary" disabled={busy || disabled}>
            {busy ? "Saving…" : label}
          </button>
          <button className="secondary" type="button" onClick={close}>
            Cancel
          </button>
        </div>
      </form>
    </Modal>
  );
}
