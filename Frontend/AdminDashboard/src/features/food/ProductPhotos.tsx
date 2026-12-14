import { useEffect, useRef, useState, type ChangeEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { apiClient } from "../../../../src/services/api";
import { readApiError } from "../../../../src/services/api-error";

export interface PhotoInfo {
  productId: string;
  version: string;
  width: number;
  height: number;
}

export const photoApi = {
  list: () => apiClient.get<PhotoInfo[]>("/food/product-images").then((r) => r.data),
  get: (productId: string) => apiClient.get<Blob>(`/food/products/${productId}/image`, { responseType: "blob" }).then((r) => r.data),
  save: (productId: string, contentBase64: string) => apiClient.put(`/food/products/${productId}/image`, { contentBase64 }).then((r) => r.data),
  remove: (productId: string) => apiClient.delete(`/food/products/${productId}/image`).then((r) => r.data),
};

export const MAX_UPLOAD_BYTES = 8 * 1024 * 1024;
const OUTPUT_WIDTH = 800;
const OUTPUT_HEIGHT = 600; // 4:3, the shape of the menu card on the gaming PCs

/** The part of the source picture inside the 4:3 frame: zoom 1 covers the frame; x and y (0..1) slide it. */
export function cropRect(imageWidth: number, imageHeight: number, zoom: number, x: number, y: number) {
  const frame = OUTPUT_WIDTH / OUTPUT_HEIGHT;
  const fitWidth = imageWidth / imageHeight > frame ? imageHeight * frame : imageWidth;
  const width = fitWidth / Math.max(1, zoom);
  const height = width / frame;
  const clamp = (v: number) => Math.min(1, Math.max(0, v));
  return { sx: (imageWidth - width) * clamp(x), sy: (imageHeight - height) * clamp(y), sw: width, sh: height };
}

export function bytesToBase64(bytes: Uint8Array): string {
  let binary = "";
  for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(binary);
}

/** Choose, frame and upload the photo players see on the gaming PCs. The server checks and re-encodes it. */
export function ProductPhotos({ products }: { products: { id: string; name: string }[] }) {
  const cache = useQueryClient();
  const photos = useQuery({ queryKey: ["food-photos"], queryFn: photoApi.list });
  const [productId, setProductId] = useState("");
  const [source, setSource] = useState<HTMLImageElement | null>(null);
  const [zoom, setZoom] = useState(1);
  const [x, setX] = useState(0.5);
  const [y, setY] = useState(0.5);
  const [current, setCurrent] = useState<string | null>(null);
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);
  const canvas = useRef<HTMLCanvasElement>(null);

  const photo = Array.isArray(photos.data) ? photos.data.find((p) => p.productId === productId) : undefined;

  useEffect(() => {
    let url: string | null = null;
    let cancelled = false;
    setCurrent(null);
    if (productId && photo) {
      photoApi.get(productId).then((blob) => {
        if (cancelled || !(blob instanceof Blob)) return;
        url = URL.createObjectURL(blob);
        setCurrent(url);
      }).catch(() => undefined);
    }
    return () => { cancelled = true; if (url) URL.revokeObjectURL(url); };
  }, [productId, photo?.version]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    const target = canvas.current;
    const context = target?.getContext("2d");
    if (!source || !target || !context) return;
    const r = cropRect(source.naturalWidth, source.naturalHeight, zoom, x, y);
    context.fillStyle = "#141923";
    context.fillRect(0, 0, OUTPUT_WIDTH, OUTPUT_HEIGHT);
    context.drawImage(source, r.sx, r.sy, r.sw, r.sh, 0, 0, OUTPUT_WIDTH, OUTPUT_HEIGHT);
  }, [source, zoom, x, y]);

  function choose(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    e.target.value = "";
    if (!file) return;
    setMessage("");
    if (!["image/jpeg", "image/png", "image/webp"].includes(file.type)) { setMessage("Choose a JPEG, PNG or WebP photo."); return; }
    if (file.size > MAX_UPLOAD_BYTES) { setMessage("The photo is too large (at most 8 MB)."); return; }
    const url = URL.createObjectURL(file);
    const image = new Image();
    image.onload = () => { setSource(image); setZoom(1); setX(0.5); setY(0.5); URL.revokeObjectURL(url); };
    image.onerror = () => { setMessage("The photo could not be read."); URL.revokeObjectURL(url); };
    image.src = url;
  }

  async function upload() {
    const target = canvas.current;
    if (!target || !productId) return;
    setBusy(true); setMessage("");
    try {
      const blob = await new Promise<Blob | null>((resolve) => target.toBlob(resolve, "image/jpeg", 0.9));
      if (!blob) throw new Error("The photo could not be prepared.");
      await photoApi.save(productId, bytesToBase64(new Uint8Array(await blob.arrayBuffer())));
      setSource(null);
      await cache.invalidateQueries({ queryKey: ["food-photos"] });
      setMessage("Photo saved. Gaming PCs show it the next time the menu opens or refreshes.");
    } catch (err) { setMessage(readApiError(err).message || "The photo could not be saved."); }
    finally { setBusy(false); }
  }

  async function remove() {
    if (!productId || !window.confirm("Remove this photo?")) return;
    setBusy(true); setMessage("");
    try {
      await photoApi.remove(productId);
      await cache.invalidateQueries({ queryKey: ["food-photos"] });
      setMessage("Photo removed.");
    } catch (err) { setMessage(readApiError(err).message || "The photo could not be removed."); }
    finally { setBusy(false); }
  }

  return (
    <section className="panel stack" aria-label="Menu photos">
      <h3>Menu photos (Gamer PC)</h3>
      <div className="row">
        <select aria-label="Product for photo" value={productId} onChange={(e) => { setProductId(e.target.value); setSource(null); setMessage(""); }}>
          <option value="">Choose a product…</option>
          {products.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
        </select>
        {productId && <input aria-label="Choose photo" type="file" accept="image/jpeg,image/png,image/webp" onChange={choose} />}
        {photo && <button type="button" disabled={busy} onClick={remove}>Remove photo</button>}
      </div>
      {message && <p role="status">{message}</p>}
      {current && !source && <img src={current} alt="Current menu photo" style={{ maxWidth: 320, borderRadius: 8 }} />}
      {source && (
        <div className="stack">
          <canvas ref={canvas} width={OUTPUT_WIDTH} height={OUTPUT_HEIGHT} aria-label="Photo preview" style={{ width: 320, height: 240, borderRadius: 8 }} />
          <label>Zoom<input aria-label="Zoom" type="range" min={1} max={4} step={0.05} value={zoom} onChange={(e) => setZoom(Number(e.target.value))} /></label>
          <label>Move left / right<input aria-label="Horizontal position" type="range" min={0} max={1} step={0.01} value={x} onChange={(e) => setX(Number(e.target.value))} /></label>
          <label>Move up / down<input aria-label="Vertical position" type="range" min={0} max={1} step={0.01} value={y} onChange={(e) => setY(Number(e.target.value))} /></label>
          <div className="row">
            <button type="button" disabled={busy} onClick={upload}>{busy ? "Saving…" : "Save photo"}</button>
            <button type="button" disabled={busy} onClick={() => setSource(null)}>Cancel</button>
          </div>
        </div>
      )}
    </section>
  );
}
