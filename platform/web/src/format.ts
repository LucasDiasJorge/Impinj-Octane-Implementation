const LOCALE = "pt-BR";

const integer = new Intl.NumberFormat(LOCALE, { maximumFractionDigits: 0 });
const compact = new Intl.NumberFormat(LOCALE, { notation: "compact", maximumFractionDigits: 1 });
const upToTwo = new Intl.NumberFormat(LOCALE, { maximumFractionDigits: 2 });
const clock = new Intl.DateTimeFormat(LOCALE, { hour: "2-digit", minute: "2-digit", second: "2-digit" });
const dayAndClock = new Intl.DateTimeFormat(LOCALE, {
  day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit",
});

export function count(value: number): string {
  return value < 100_000 ? integer.format(value) : compact.format(value);
}

/** Número com até duas casas, como 24,5. */
export function decimal(value: number): string {
  return upToTwo.format(value);
}

export function bytes(value: number): string {
  const units = ["bytes", "KB", "MB", "GB"];
  const index = Math.min(units.length - 1, Math.floor(Math.log(Math.max(1, value)) / Math.log(1024)));
  return `${(value / 1024 ** index).toLocaleString(LOCALE, { maximumFractionDigits: 1 })} ${units[index]}`;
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
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) {
    return `${minutes} min`;
  }
  if (minutes < 2_880) {
    const rest = minutes % 60;
    return rest === 0 || minutes >= 600 ? `${Math.round(minutes / 60)} h` : `${Math.floor(minutes / 60)} h ${rest} min`;
  }
  return `${Math.round(minutes / 1_440)} dias`;
}

/** Limite de faixa em unidade cheia: 1 min, 4 h, 1 dia. */
export function span(seconds: number): string {
  if (seconds < 60) {
    return `${seconds} s`;
  }
  if (seconds < 3_600) {
    return `${count(seconds / 60)} min`;
  }
  return seconds < 86_400 ? `${count(seconds / 3_600)} h` : plural(seconds / 86_400, "dia", "dias");
}

export function capitalize(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1);
}

/** Rótulo de eixo: mil e milhão abreviados desde cedo, para todos terem a mesma forma. */
export function axis(value: number): string {
  return value < 10_000 ? integer.format(value) : compact.format(value);
}

const shortDay = new Intl.DateTimeFormat(LOCALE, { day: "2-digit", month: "2-digit" });
const longDay = new Intl.DateTimeFormat(LOCALE, { weekday: "long", day: "numeric", month: "long" });
const moment = new Intl.DateTimeFormat(LOCALE, { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" });

/** Dia e mês, como 25/12. */
export function day(iso: string): string {
  return shortDay.format(new Date(iso));
}

/** Como "Quinta-feira, 25 de dezembro". */
export function fullDay(iso: string): string {
  return capitalize(longDay.format(new Date(iso)));
}

/** Data completa com hora, como 25/12/2026, 14:00. */
export function fullMoment(iso: string): string {
  return moment.format(new Date(iso));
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

const INSIGHTS: Record<string, string> = {
  "parasite-tags": "Tag parada na passagem",
  "foreign-tags": "Tags de outra empresa",
  "unprogrammed-tags": "Tags não gravadas",
  "ghost-reads": "Leituras fantasma",
  "duplicate-epc": "EPC repetido",
  "unstable-tags": "Tags instáveis",
  "antenna-silent": "Antena parou de ler",
  "antenna-weak": "Antena com sinal fraco",
  "reader-offline": "Leitor fora do ar",
  "clock-skew": "Relógio do leitor errado",
  "delivery-failing": "Entrega falhando",
  "delivery-rejected": "Eventos recusados",
  "volume-anomaly": "Movimento fora do normal",
};

export function insightKind(value: string): string {
  return INSIGHTS[value] ?? value;
}

export const weekdays = ["domingo", "segunda", "terça", "quarta", "quinta", "sexta", "sábado"] as const;
