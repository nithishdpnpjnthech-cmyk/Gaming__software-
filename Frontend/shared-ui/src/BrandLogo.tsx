import GcmsLogo from "../assets/gcms-logo.svg?component";
import "./brand-logo.css";

const sizes = { sm: 24, md: 32, sidebar: 40, lg: 64, xl: 120 };

export function BrandLogo({
  size = "md",
  showText = false,
}: {
  size?: keyof typeof sizes;
  showText?: boolean;
}) {
  return (
    <span className="brand-logo">
      <GcmsLogo
        width={sizes[size]}
        height={sizes[size]}
        aria-hidden={showText || undefined}
      />
      {showText && (
        <strong>
          GCMS<small>Gaming Cafe</small>
        </strong>
      )}
    </span>
  );
}
