import type { Plan } from "./types";
export const minute = 60000;
export const delay = () =>
  new Promise<void>((resolve) => window.setTimeout(resolve, 220));
export const demoPlans: Plan[] = [
  { id: "P1", name: "Hourly", minutes: 60, price: 120 },
  { id: "P2", name: "3 hour combo", minutes: 180, price: 320 },
  { id: "P3", name: "5 hour marathon", minutes: 300, price: 490 },
  { id: "P4", name: "Night pass", minutes: 480, price: 650 },
];
export const demoMenu = [
  { id: "fries", name: "Peri-peri fries", price: 95 },
  { id: "nachos", name: "Loaded nachos", price: 135 },
  { id: "wrap", name: "Paneer wrap", price: 125 },
  { id: "coffee", name: "Cold brew", price: 110 },
  { id: "soda", name: "Orange soda", price: 65 },
  { id: "brownie", name: "Chocolate brownie", price: 90 },
];
export function readDemo<T>(key: string, fallback: T): T {
  try {
    const raw = localStorage.getItem(key);
    return raw ? (JSON.parse(raw) as T) : fallback;
  } catch {
    return fallback;
  }
}
export function writeDemo<T>(key: string, value: T) {
  localStorage.setItem(key, JSON.stringify(value));
}
