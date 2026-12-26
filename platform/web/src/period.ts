import { fullMoment } from "./format.js";
import type { ReportQuery } from "./api.js";

export type Preset = "hoje" | "24h" | "7d" | "30d" | "outro";

export const presets: { value: Preset; label: string }[] = [
  { value: "hoje", label: "Hoje" },
  { value: "24h", label: "24 horas" },
  { value: "7d", label: "7 dias" },
  { value: "30d", label: "30 dias" },
  { value: "outro", label: "Outro período" },
];

const STORAGE = "rfid-platform.period";
const HOUR = 3_600_000;
const MAX_DAYS = 366;

export interface Selection {
  preset: Preset;
  /** Datas locais, no formato do campo datetime-local. Só valem em "outro". */
  from: string;
  to: string;
}

export function loadSelection(): Selection {
  try {
    const saved = JSON.parse(sessionStorage.getItem(STORAGE) ?? "null") as Selection | null;
    if (saved && presets.some(preset => preset.value === saved.preset)) {
      return saved;
    }
  } catch {
    // Valor antigo ou corrompido: volta ao padrão.
  }
  return { preset: "24h", from: "", to: "" };
}

export function saveSelection(selection: Selection): void {
  sessionStorage.setItem(STORAGE, JSON.stringify(selection));
}

function startOfDay(daysAgo: number): Date {
  const date = new Date();
  date.setHours(0, 0, 0, 0);
  date.setDate(date.getDate() - daysAgo);
  return date;
}

/** Dias contam da meia-noite, para o primeiro ponto do gráfico não ser um dia pela metade. */
export function resolve(selection: Selection): ReportQuery | string {
  const now = new Date();
  const starts: Record<Exclude<Preset, "outro">, () => Date> = {
    "hoje": () => startOfDay(0),
    "24h": () => new Date(Math.floor(now.getTime() / HOUR) * HOUR - 23 * HOUR),
    "7d": () => startOfDay(6),
    "30d": () => startOfDay(29),
  };

  if (selection.preset !== "outro") {
    return { from: starts[selection.preset]().toISOString(), to: now.toISOString() };
  }
  if (!selection.from || !selection.to) {
    return "Escolha o início e o fim do período.";
  }

  const from = new Date(selection.from);
  const to = new Date(selection.to);
  if (from >= to) {
    return "O início precisa vir antes do fim.";
  }
  return to.getTime() - from.getTime() > MAX_DAYS * 24 * HOUR
    ? `O período vai até ${MAX_DAYS} dias.`
    : { from: from.toISOString(), to: to.toISOString() };
}

export function toLocalInput(date: Date): string {
  return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
}

export function describe(query: ReportQuery): string {
  return `De ${fullMoment(query.from)} a ${fullMoment(query.to)}`;
}

/** Parte do nome do arquivo CSV, como 2026-12-24-a-2026-12-25. */
export function fileSuffix(query: ReportQuery): string {
  return [query.from, query.to].map(iso => toLocalInput(new Date(iso)).slice(0, 10)).join("-a-");
}
