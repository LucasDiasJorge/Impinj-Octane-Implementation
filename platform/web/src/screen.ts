import type { Params } from "../sinapse/sinapse.js";

/** O que manter atualizado enquanto a tela está aberta. */
export interface Live {
  every: number;
  refresh: () => Promise<void>;
}

/** Desenha a tela e devolve como mantê-la em dia, ou null quando ela não muda sozinha. */
export type Screen = (view: HTMLElement, params: Params) => Live | null;

export const LIVE_INTERVAL = 3_000;
