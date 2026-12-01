import { useState } from "react";
import { useSearchParams } from "react-router-dom";
import {
  DataTable,
  FormField,
  PageHeading,
  StatCard,
  money,
} from "../../../../shared-ui/src/ui";
import { RecordForm } from "../../components/ui/RecordForm";
import { useCafeUpdate } from "../../services/cafe";
import { amount, cafeRevenue } from "../../services/operations";
import type { Cafe } from "../../types";

const categories = [
  "Rent",
  "Power",
  "Internet",
  "Salary",
  "Purchases",
  "Other",
];

export function Expenses({ data }: { data: Cafe }) {
  const [search] = useSearchParams();
  const [adding, setAdding] = useState(search.has("new"));
  const { save, busy } = useCafeUpdate();
  const rows = data.expenses ?? [];
  const total = rows.reduce((sum, row) => sum + row.amount, 0);
  const revenue = cafeRevenue(data);
  return (
    <div className="stack">
      <PageHeading
        title="Expenses"
        description="Track operating costs and compare them with revenue recorded in this demo."
        actions={
          <button className="primary" onClick={() => setAdding(true)}>
            Add expense
          </button>
        }
      />
      <div className="grid">
        <StatCard label="Recorded revenue" value={money(revenue)} />
        <StatCard label="Recorded expenses" value={money(total)} />
        <StatCard
          label="Revenue less expenses"
          value={money(revenue - total)}
        />
      </div>
      <DataTable
        rows={rows}
        columns={[
          {
            label: "Date",
            value: (row) => new Date(row.time).toLocaleDateString("en-IN"),
          },
          { label: "Category", value: (row) => row.category },
          { label: "Description", value: (row) => row.description },
          {
            label: "Amount",
            value: (row) => row.amount,
            render: (row) => money(row.amount),
          },
        ]}
      />
      {adding && (
        <RecordForm
          title="Add expense"
          label="Add expense"
          busy={busy}
          close={() => setAdding(false)}
          submit={(values) =>
            save(
              (draft) => {
                const description = String(values.description).trim();
                if (!description)
                  throw new Error("Enter an expense description.");
                (draft.expenses ??= []).unshift({
                  id: crypto.randomUUID(),
                  description,
                  category: String(values.category),
                  amount: amount(values.amount, 0.01),
                  time: Date.now(),
                });
              },
              "Expense added",
              () => setAdding(false),
            )
          }
        >
          <FormField label="Description">
            <input name="description" required maxLength={160} />
          </FormField>
          <FormField label="Category">
            <select name="category">
              {categories.map((category) => (
                <option key={category}>{category}</option>
              ))}
            </select>
          </FormField>
          <FormField label="Amount (INR)">
            <input name="amount" type="number" min=".01" step=".01" required />
          </FormField>
        </RecordForm>
      )}
    </div>
  );
}
