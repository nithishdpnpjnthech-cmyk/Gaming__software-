import { localDate } from "../../../shared-ui/src/ui";
import {
  roles,
  stationTypes,
  type Cafe,
  type Status,
  type StationType,
} from "../types";
const now = Date.now();
const names = [
  "Arjun Rao",
  "Meera Nair",
  "Kabir Shah",
  "Ananya Reddy",
  "Rohan Iyer",
  "Diya Patel",
  "Ishaan Sen",
  "Tara Das",
  "Aarav Kapoor",
  "Nisha Menon",
];
const titles = [
  "Valorant",
  "Counter-Strike 2",
  "Fortnite",
  "Rocket League",
  "Minecraft",
  "EA Sports FC",
  "Tekken 8",
  "Forza Horizon 5",
  "Overwatch 2",
  "Apex Legends",
  "Dota 2",
  "GTA V",
];
const foods = [
  "Peri-peri fries",
  "Loaded nachos",
  "Paneer wrap",
  "Chicken sliders",
  "Veg momos",
  "Hakka noodles",
  "Mozzarella sticks",
  "Chilli toast",
  "Butter popcorn",
  "Margherita pizza",
  "Cold brew",
  "Masala chai",
  "Mango shake",
  "Iced lemon tea",
  "Hot chocolate",
  "Orange soda",
  "Ginger ale",
  "Mineral water",
  "Blueberry smoothie",
  "Filter coffee",
  "Tandoori sandwich",
  "Chocolate brownie",
  "Caramel waffle",
  "Vanilla sundae",
  "Choco-chip cookie",
  "Banana bread",
  "Spiced wedges",
  "Corn nuggets",
  "Falafel pita",
  "Potato twister",
  "Cappuccino",
  "Espresso",
  "Peach iced tea",
  "Pineapple cooler",
  "Strawberry shake",
  "Lime soda",
  "Coconut water",
  "Mint mojito",
  "Protein bar",
  "Club sandwich",
];
const types: StationType[] = [
  ...Array<StationType>(20).fill("PC"),
  ...Array<StationType>(4).fill("PS5"),
  ...Array<StationType>(4).fill("Xbox"),
  "VIP room",
  "VIP room",
];
const status: Status[] = [
  "Reserved",
  "Maintenance",
  "Offline",
  "Available",
  "Available",
];
const dateAfter = (days: number) => {
  const date = new Date(now);
  date.setDate(date.getDate() + days);
  return localDate(date);
};
export function seed(): Cafe {
  return {
    stations: types.map((type, i) => ({
      id: "S" + (i + 1),
      name:
        type +
        " " +
        String(types.slice(0, i + 1).filter((v) => v === type).length).padStart(
          2,
          "0",
        ),
      type,
      status:
        i < 12
          ? "In Use"
          : i < 20
            ? "Available"
            : status[(i - 20) % status.length],
    })),
    members: Array.from({ length: 100 }, (_, i) => ({
      id: "M" + (1001 + i),
      name:
        i < 10
          ? names[i]
          : names[i % 10].split(" ")[0] +
            " " +
            [
              "Krishnan",
              "Verma",
              "Sharma",
              "Bose",
              "Jain",
              "Kulkarni",
              "Gupta",
              "Saxena",
              "Murthy",
              "Malhotra",
            ][Math.floor(i / 10)],
      phone: String(9000012000 + i),
      birthday: i === 0 ? dateAfter(0) : undefined,
      wallet: 150 + ((i * 73) % 1700),
      points: 40 + i * 19,
      tier: i % 3 === 0 ? "Gold" : i % 3 === 1 ? "Silver" : "Bronze",
      banned: i === 97,
      joined: now - Math.floor(i / 3) * 86400000,
    })),
    sessions: Array.from({ length: 200 }, (_, i) => {
      const started =
        i < 12 ? now - (i + 12) * 60000 : now - (i - 11) * 3600000;
      return {
        id: "SES-" + (1000 + i),
        station: "S" + ((i % 30) + 1),
        member: "M" + (1001 + (i % 100)),
        started,
        ends:
          i < 12
            ? now + (15 + i * 5) * 60000
            : Math.min(now, started + 3600000),
        mode: i % 2 ? "Postpaid" : "Prepaid",
        state: i < 12 ? "Active" : "Ended",
        amount: 80 + ((i * 23) % 280),
      };
    }),
    menu: foods.map((name, i) => ({
      id: "F" + (i + 1),
      name,
      category:
        (i >= 10 && i < 20) || (i >= 30 && i < 38)
          ? "Drinks"
          : i >= 21 && i < 26
            ? "Desserts"
            : "Snacks",
      price: 35 + ((i * 23) % 215),
      stock: i % 9 === 0 ? 3 : 12 + (i % 19),
    })),
    bookings: Array.from({ length: 20 }, (_, i) => ({
      id: "BK-" + (i + 101),
      station: "S" + (23 + (i % 8)),
      member: "M" + (1001 + i),
      date: dateAfter(Math.floor(i / 2)),
      time: i % 2 ? "18:00" : "15:00",
      state: "Confirmed",
    })),
    staff: [
      "Naveen Kumar",
      "Priya Menon",
      "Sneha Roy",
      "Harish Nair",
      "Alisha Jain",
    ].map((name, i) => ({
      id: "ST" + (i + 1),
      name,
      role: roles[Math.min(2, i)],
      shift: i < 3 ? "10:00–18:00" : "16:00–00:00",
      present: i < 3,
    })),
    tournaments: [
      "Friday Frag Night",
      "Rivals Cup",
      "Rocket League Doubles",
    ].map((name, i) => ({
      id: "T" + (i + 1),
      name,
      game: titles[i === 2 ? 3 : i],
      date: dateAfter((i + 1) * 7),
      prize: 5000 + i * 2500,
      players: names.slice(i, i + 6),
    })),
    orders: [
      { id: "O101", item: "Peri-peri fries", station: "S2", state: "Pending" },
      { id: "O102", item: "Cold brew", station: "S6", state: "Preparing" },
    ],
    games: titles.map((name, i) => ({
      id: "G" + i,
      name,
      category: [
        "Shooter",
        "Shooter",
        "Battle royale",
        "Sports",
        "Sandbox",
        "Sports",
        "Fighting",
        "Racing",
      ][i % 8],
      platform: stationTypes[i % 4],
      status: i === 6 ? "Updating" : "Installed",
      color: ["#5035a8", "#a43f68", "#146a81", "#546abc"][i % 4],
    })),
    notices: [
      {
        id: "N1",
        title: "Low stock",
        detail: "Peri-peri fries are down to 3 portions.",
        read: false,
      },
      {
        id: "N2",
        title: "Upcoming tournament",
        detail: "Friday Frag Night registration is open.",
        read: false,
      },
      {
        id: "N3",
        title: "Station maintenance",
        detail: "PS5 03 is scheduled for controller calibration.",
        read: true,
      },
    ],
    plans: [
      { id: "P1", name: "Hourly", minutes: 60, price: 120 },
      { id: "P2", name: "3 hour combo", minutes: 180, price: 320 },
      { id: "P3", name: "5 hour marathon", minutes: 300, price: 490 },
      { id: "P4", name: "Night pass", minutes: 480, price: 650 },
    ],
    settings: {
      business: "Pulse Gaming Café",
      hours: "10:00–00:00",
      tax: 18,
      coupon: "GG10",
      discount: 10,
      stationGroups: "PC, PS5, Xbox, VIP room",
      alerts: true,
    },
    activityTimes: [5, 12, 26, 43].map((minutes) => now - minutes * 60000),
    activity: [
      "New booking confirmed for Xbox 01",
      "PC 04 session started",
      "Cold brew order sent to the kitchen",
      "PS5 03 marked for maintenance",
    ],
    invoices: [],
  };
}
