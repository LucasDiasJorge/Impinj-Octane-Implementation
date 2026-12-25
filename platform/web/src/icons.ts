import { s } from "./dom.js";

export type Tone = "good" | "warning" | "critical" | "info" | "idle";

/** A forma muda junto com a cor, para o estado nunca depender só da cor. */
const SHAPES: Record<Tone, string> = {
  good: "M8 1a7 7 0 1 0 0 14A7 7 0 0 0 8 1Zm3.4 5.3-4 4.2a.8.8 0 0 1-1.1 0L4.5 8.7l1.1-1.1 1.3 1.2 3.4-3.6Z",
  warning: "M8 1.2c.4 0 .7.2.9.5l6 10.8c.4.7-.1 1.5-.9 1.5H2c-.8 0-1.3-.8-.9-1.5l6-10.8c.2-.3.5-.5.9-.5Zm-.8 4.3v4h1.6v-4Zm0 5.2v1.6h1.6v-1.6Z",
  critical: "M5.2 1h5.6L15 5.2v5.6L10.8 15H5.2L1 10.8V5.2Zm2 3.2v4.6h1.6V4.2Zm0 6v1.6h1.6v-1.6Z",
  info: "M8 1a7 7 0 1 0 0 14A7 7 0 0 0 8 1Zm-.8 3.2h1.6v1.6H7.2Zm0 2.8h1.6v4.8H7.2Z",
  idle: "M8 1a7 7 0 1 0 0 14A7 7 0 0 0 8 1Zm0 1.6a5.4 5.4 0 1 1 0 10.8A5.4 5.4 0 0 1 8 2.6Z",
};

export function icon(tone: Tone): SVGElement {
  return s("svg", { class: `icon ${tone}`, viewBox: "0 0 16 16", width: 16, height: 16, "aria-hidden": "true" },
    s("path", { d: SHAPES[tone], "fill-rule": "evenodd" }));
}
