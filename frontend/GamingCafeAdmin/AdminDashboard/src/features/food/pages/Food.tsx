import { useSearchParams } from "react-router-dom";
import { useState } from "react";
import {
  DataTable,
  FormField,
  PageHeading,
  StatusBadge,
  Tabs,
  money,
} from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useCafeUpdate } from "../../../services/cafe";
import type { Cafe, MenuItem, Order } from "../../../types";
export function Food({ data }: { data: Cafe }) {
  const [edit, setEdit] = useState<MenuItem | null>(null);
  const [remove, setRemove] = useState<MenuItem | null>(null);
  const [search] = useSearchParams();
  const [order, setOrder] = useState(search.has("new"));
  const { save, busy } = useCafeUpdate();
  const blank: MenuItem = {
    id: "",
    name: "",
    category: "Snacks",
    price: 0,
    stock: 0,
  };
  const columns = [
    { label: "Item", value: (m: MenuItem) => m.name },
    { label: "Category", value: (m: MenuItem) => m.category },
    {
      label: "Price",
      value: (m: MenuItem) => m.price,
      render: (m: MenuItem) => money(m.price),
    },
    {
      label: "Stock",
      value: (m: MenuItem) => m.stock,
      render: (m: MenuItem) => (
        <span className={m.stock < 5 ? "danger" : ""}>
          {m.stock}
          {m.stock < 5 ? " · Low stock" : ""}
        </span>
      ),
    },
  ];
  const next: Partial<Record<Order["state"], Order["state"]>> = {
    Pending: "Preparing",
    Preparing: "Delivered",
  };
  return (
    <>
      <PageHeading
        title="Food & beverage"
        description="Manage the menu, kitchen queue and stock."
        actions={
          <div className="row">
            <button className="secondary" onClick={() => setOrder(true)}>
              New order
            </button>
            <button className="primary" onClick={() => setEdit(blank)}>
              Add menu item
            </button>
          </div>
        }
      />
      <Tabs
        items={[
          {
            label: "Menu",
            content: (
              <DataTable
                rows={data.menu}
                columns={columns}
                actions={(m) => (
                  <div className="row">
                    <button className="secondary" onClick={() => setEdit(m)}>
                      Edit
                    </button>
                    <button
                      className="secondary danger"
                      onClick={() => setRemove(m)}
                    >
                      Delete
                    </button>
                  </div>
                )}
              />
            ),
          },
          {
            label: "Order queue",
            content: (
              <DataTable
                rows={data.orders}
                columns={[
                  { label: "Order", value: (o) => o.id },
                  { label: "Item", value: (o) => o.item },
                  {
                    label: "Station",
                    value: (o) =>
                      data.stations.find((s) => s.id === o.station)?.name ??
                      o.station,
                  },
                  {
                    label: "State",
                    value: (o) => o.state,
                    render: (o) => <StatusBadge status={o.state} />,
                  },
                ]}
                actions={(o) => {
                  const state = next[o.state];
                  return (
                    state && (
                      <button
                        className="secondary"
                        disabled={busy}
                        onClick={() =>
                          save((d) => {
                            const current = d.orders.find((r) => r.id === o.id);
                            if (!current || current.state !== o.state)
                              throw new Error("The order has already changed.");
                            current.state = state;
                          }, "Order marked " + state.toLowerCase())
                        }
                      >
                        Mark {state.toLowerCase()}
                      </button>
                    )
                  );
                }}
              />
            ),
          },
          {
            label: "Inventory",
            content: (
              <DataTable
                rows={[...data.menu].sort((a, b) => a.stock - b.stock)}
                columns={columns}
                actions={(m) => (
                  <button className="secondary" onClick={() => setEdit(m)}>
                    Adjust stock
                  </button>
                )}
              />
            ),
          },
        ]}
      />
      {edit && (
        <RecordForm
          title={edit.id ? "Edit menu item" : "Add menu item"}
          close={() => setEdit(null)}
          busy={busy}
          submit={(v) =>
            save(
              (d) => {
                const item = {
                  id: edit.id || crypto.randomUUID(),
                  name: String(v.name).trim(),
                  category: String(v.category),
                  price: Number(v.price),
                  stock: Number(v.stock),
                };
                if (!item.name) throw new Error("Enter an item name.");
                d.menu = edit.id
                  ? d.menu.map((m) => (m.id === edit.id ? item : m))
                  : [item, ...d.menu];
              },
              "Menu saved",
              () => setEdit(null),
            )
          }
        >
          <FormField label="Name">
            <input name="name" required defaultValue={edit.name} />
          </FormField>
          <FormField label="Category">
            <select name="category" defaultValue={edit.category}>
              {["Snacks", "Drinks", "Desserts"].map((c) => (
                <option key={c}>{c}</option>
              ))}
            </select>
          </FormField>
          <FormField label="Price (₹)">
            <input
              name="price"
              type="number"
              min="1"
              step=".01"
              required
              defaultValue={edit.price || undefined}
            />
          </FormField>
          <FormField label="Stock">
            <input
              name="stock"
              type="number"
              min="0"
              required
              defaultValue={edit.stock}
            />
          </FormField>
        </RecordForm>
      )}
      {remove && (
        <RecordForm
          title="Delete menu item"
          label="Delete"
          close={() => setRemove(null)}
          busy={busy}
          submit={() =>
            save(
              (d) => {
                d.menu = d.menu.filter((m) => m.id !== remove.id);
              },
              "Menu item deleted",
              () => setRemove(null),
            )
          }
        >
          <p>Remove {remove.name} from the menu?</p>
        </RecordForm>
      )}
      {order && (
        <RecordForm
          title="New food order"
          label="Place order"
          close={() => setOrder(false)}
          busy={busy}
          submit={(v) =>
            save(
              (d) => {
                const item = d.menu.find((m) => m.id === v.item);
                if (!item || item.stock < 1)
                  throw new Error("That item is out of stock.");
                item.stock -= 1;
                d.orders.unshift({
                  id: "O-" + crypto.randomUUID().slice(0, 6),
                  item: item.name,
                  price: item.price,
                  sessionId:
                    d.sessions.find(
                      (s) => s.station === v.station && s.state !== "Ended",
                    )?.id ?? "",
                  station: String(v.station),
                  state: "Pending",
                });
              },
              "Order placed",
              () => setOrder(false),
            )
          }
        >
          <FormField label="Menu item">
            <select name="item" required>
              {data.menu
                .filter((m) => m.stock > 0)
                .map((m) => (
                  <option key={m.id} value={m.id}>
                    {m.name}
                  </option>
                ))}
            </select>
          </FormField>
          <FormField label="Station">
            <select name="station" required>
              {data.stations.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.name}
                </option>
              ))}
            </select>
          </FormField>
        </RecordForm>
      )}
    </>
  );
}
