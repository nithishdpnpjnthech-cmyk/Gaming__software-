import { z } from "zod";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import {
  ChartCard,
  FormField,
  PageHeading,
} from "../../../../../shared-ui/src/ui";
import { useCafeUpdate } from "../../../services/cafe";
import type { Cafe } from "../../../types";
const schema = z.object({
  business: z.string().trim().min(2, "Enter a business name."),
  hours: z.string().trim().min(3, "Enter business hours."),
  tax: z.number().min(0).max(100),
  coupon: z.string().trim(),
  discount: z.number().min(0).max(100),
  stationGroups: z.string().trim().min(2, "Enter at least one group."),
  alerts: z.boolean(),
  rates: z.array(
    z.object({
      id: z.string(),
      price: z.number().positive("Enter a positive price."),
      minutes: z.number().int().positive("Enter a positive duration."),
    }),
  ),
});
export function SettingsPage({
  data,
  offersOnly = false,
}: {
  data: Cafe;
  offersOnly?: boolean;
}) {
  const { save, busy } = useCafeUpdate();
  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: { ...data.settings, rates: data.plans },
  });
  return (
    <>
      <PageHeading
        title={offersOnly ? "Offers" : "Settings"}
        description={
          offersOnly
            ? "Update the coupon shown on the cafe display and accepted at checkout."
            : "Configure the cafe, rates, tax and alerts."
        }
      />
      <form
        className="stack"
        onSubmit={handleSubmit(({ rates, ...settings }) =>
          save(
            (d) => {
              if (offersOnly) {
                d.settings.coupon = settings.coupon;
                d.settings.discount = settings.discount;
                return;
              }
              d.settings = settings;
              d.plans = d.plans.map((p) => ({
                ...p,
                ...rates.find((r) => r.id === p.id),
              }));
            },
            offersOnly ? "Offer saved" : "Settings saved",
          ),
        )}
      >
        <div className="two">
          {!offersOnly && (
            <ChartCard title="Business">
              <FormField label="Business name" error={errors.business?.message}>
                <input {...register("business")} />
              </FormField>
              <FormField label="Business hours" error={errors.hours?.message}>
                <input {...register("hours")} />
              </FormField>
              <FormField
                label="Station groups"
                error={errors.stationGroups?.message}
              >
                <input {...register("stationGroups")} />
              </FormField>
              <label className="row">
                <input type="checkbox" {...register("alerts")} />
                Enable low-stock notifications
              </label>
            </ChartCard>
          )}
          <ChartCard title={offersOnly ? "Checkout coupon" : "Tax & coupons"}>
            {!offersOnly && (
              <FormField label="Tax (%)" error={errors.tax?.message}>
                <input
                  type="number"
                  min="0"
                  max="100"
                  step=".01"
                  {...register("tax", { valueAsNumber: true })}
                />
              </FormField>
            )}
            <FormField label="Coupon code">
              <input {...register("coupon")} />
            </FormField>
            <FormField label="Discount (%)" error={errors.discount?.message}>
              <input
                type="number"
                min="0"
                max="100"
                step=".01"
                {...register("discount", { valueAsNumber: true })}
              />
            </FormField>
          </ChartCard>
        </div>
        {!offersOnly && (
          <ChartCard title="Pricing rules">
            <div className="grid">
              {data.plans.map((plan, i) => (
                <section key={plan.id} className="stack">
                  <h3>{plan.name}</h3>
                  <input type="hidden" {...register(`rates.${i}.id`)} />
                  <FormField
                    label="Minutes"
                    error={errors.rates?.[i]?.minutes?.message}
                  >
                    <input
                      type="number"
                      min="1"
                      {...register(`rates.${i}.minutes`, {
                        valueAsNumber: true,
                      })}
                    />
                  </FormField>
                  <FormField
                    label="Price (₹)"
                    error={errors.rates?.[i]?.price?.message}
                  >
                    <input
                      type="number"
                      min=".01"
                      step=".01"
                      {...register(`rates.${i}.price`, { valueAsNumber: true })}
                    />
                  </FormField>
                </section>
              ))}
            </div>
          </ChartCard>
        )}
        <div>
          <button className="primary" disabled={busy}>
            {offersOnly ? "Save offer" : "Save settings"}
          </button>
        </div>
      </form>
    </>
  );
}
