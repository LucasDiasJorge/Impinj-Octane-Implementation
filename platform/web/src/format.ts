const LOCALE = "pt-BR";

const integer = new Intl.NumberFormat(LOCALE, { maximumFractionDigits: 0 });
const compact = new Intl.NumberFormat(LOCALE, { notation: "compact", maximumFractionDigits: 1 });
const clock = new Intl.DateTimeFormat(LOCALE, { hour: "2-digit", minute: "2-digit", second: "2-digit" });
const dayAndClock = new Intl.DateTimeFormat(LOCALE, {
  day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit",
});

export function count(value: number): string {
  return value < 100_000 ? integer.format(value) : compact.format(value);
}

export function plural(value: number, one: string, many: string): string {
  return `${count(value)} ${value === 1 ? one : many}`;
}

/** Arredonda para baixo: 99,97% não pode aparecer como 100%. */
export function percent(fraction: number, digits = 0): string {
  const scale = 10 ** digits;
  const value = Math.floor(fraction * 100 * scale) / scale;
  return `${value.toLocaleString(LOCALE, { minimumFractionDigits: digits, maximumFractionDigits: digits })}%`;
}

export function decibels(value: number | undefined): string {
  return value === undefined ? "–" : `${value.toLocaleString(LOCALE, { maximumFractionDigits: 0 })} dBm`;
}

export function time(iso: string): string {
  return clock.format(new Date(iso));
}

export function dateTime(iso: string): string {
  const date = new Date(iso);
  return date.toDateString() === new Date().toDateString() ? clock.format(date) : dayAndClock.format(date);
}

export function duration(seconds: number | undefined): string {
  if (seconds === undefined) {
    return "–";
  }
  if (seconds < 90) {
    return `${Math.round(seconds)} s`;
  }
  if (seconds < 5400) {
    return `${Math.round(seconds / 60)} min`;
  }
  return seconds < 172_800 ? `${Math.round(seconds / 3600)} h` : `${Math.round(seconds / 86_400)} dias`;
}

/** Hora cheia no fuso de quem está vendo, como 14:00. */
export function hour(iso: string): string {
  return new Date(iso).toLocaleTimeString(LOCALE, { hour: "2-digit", minute: "2-digit" });
}

export function ago(iso: string, now: string): string {
  const seconds = (Date.parse(now) - Date.parse(iso)) / 1000;
  return seconds < 5 ? "agora" : `há ${duration(seconds)}`;
}

export function since(iso: string, now: string): string {
  return duration(Math.max(0, (Date.parse(now) - Date.parse(iso)) / 1000));
}

const SCHEMES: Record<string, string> = {
  "sgtin-96": "Produto (SGTIN)",
  "sgtin-198": "Produto (SGTIN-198)",
  "sscc-96": "Volume logístico (SSCC)",
  "sgln-96": "Local (SGLN)",
  "grai-96": "Ativo retornável (GRAI)",
  "giai-96": "Ativo (GIAI)",
  "gid-96": "GID",
  unprogrammed: "Não gravada",
  blank: "EPC vazio",
  unknown: "Codificação própria",
};

export const schemeNames = SCHEMES;

export function scheme(value: string): string {
  return SCHEMES[value] ?? value;
}

const EVENTS: Record<string, string> = {
  "tag.entered": "Entrou",
  "tag.moved": "Mudou de zona",
  "tag.departed": "Saiu",
  "reader.online": "Leitor conectado",
  "reader.offline": "Leitor fora do ar",
  "insight.raised": "Insight",
};

export const eventNames = EVENTS;

export function eventType(value: string): string {
  return EVENTS[value] ?? value;
}
