import { SafeHtml } from './core.js';
export * from './core.js';
export { STAGE, createScene } from './scene.js';
export type { CellRow, Chart, Scene, SceneFlow, SceneLink, SceneNode, SceneOptions, Stage, Timeline, TimelineItem, Tone, Zone } from './scene.js';
export type Theme = 'dark' | 'light' | 'sepia' | 'system';
export type Mode = 'dark' | 'light' | 'sepia';
type Vars = Record<string, string>;
interface SaveOption {
    save?: boolean;
}
/** 'dark' | 'light' | 'sepia' | 'system'. save: false aplica só nesta abertura (sem lembrar). A sépia é o claro com data-tone="sepia". */
export declare function applyTheme(theme?: Theme, { save }?: SaveOption): void;
/** As fontes do kit: 'opendyslexic' (padrão), 'atkinson' (Atkinson Hyperlegible), 'lexend', 'literata' (serifada) e 'system'. */
export declare const FONTS: readonly ['opendyslexic', 'atkinson', 'lexend', 'literata', 'system'];
export type Font = (typeof FONTS)[number];
export declare const fontOf: (font: string | null | undefined) => Font;
export declare function applyFont(font?: string): void;
/** true liga o fundo translúcido (degradê da cor de destaque sob uma camada do tema). */
export declare function applyBackdrop(on?: boolean): void;
/** Contraste WCAG entre duas cores #rrggbb (1 a 21). */
export declare const contrast: (a: string, b: string) => number;
/** Paleta de 7 tons (do mais claro ao mais escuro) a partir de uma cor: a escolhida fica no meio (índice 3). */
export declare const paletteFrom: (accent: string) => string[];
/** Variáveis CSS do destaque para um tema: --accent preenche, --accent-ink é o tom legível como TEXTO (4,5:1 com o fundo). */
export declare function accentVars(base: string, mode: Mode): Vars;
/** Troca a cor de destaque (#rrggbb); null volta ao azul padrão. Recalcula os tons para os dois temas. */
export declare function applyAccent(base: string | null, { save }?: SaveOption): void;
/** Aplica o que ficou guardado (ou os padrões). Chame uma vez ao abrir. ?theme=light|sepia e ?font=atkinson|lexend|literata|system valem só para a abertura. */
export declare function initAppearance({ theme }?: {
    theme?: Theme;
}): void;
export interface ToastAction {
    label: string;
    onClick?: () => void;
}
export interface ToastOptions {
    type?: 'ok' | 'error' | 'info';
    action?: ToastAction | null;
    actions?: ToastAction[] | null; /** ms até sumir; 0 = fica */
    timeout?: number;
}
/** toast('Salvo', { type: 'ok' | 'error' | 'info', action: { label, onClick }, timeout: 4500 }). */
export declare function toast(message: string, { type, action, actions, timeout }?: ToastOptions): HTMLDivElement;
/** O que uma ação do diálogo devolve: value, ou o retorno de collect(dialog) (útil para ler os campos). */
export interface DialogAction<T> {
    label: string;
    value?: T | null;
    primary?: boolean;
    danger?: boolean;
    collect?: (dialog: HTMLDialogElement) => T | null;
}
export interface DialogOptions<T> {
    title?: string;
    body?: string | SafeHtml;
    actions?: DialogAction<T>[];
    wide?: boolean;
    onOpen?: (dialog: HTMLDialogElement) => void;
}
/**
 * openDialog({ title, body, actions: [{ label, value, primary, danger, collect(dialog) }], wide, onOpen }) → Promise.
 * Resolve com o value (ou o retorno de collect) da ação clicada; null ao fechar/cancelar. Um diálogo novo cancela o aberto.
 */
export declare function openDialog<T = unknown>({ title, body, actions, wide, onOpen }?: DialogOptions<T>): Promise<T | null>;
export declare function confirmDialog(message: string, { title, okLabel, danger }?: {
    title?: string;
    okLabel?: string;
    danger?: boolean;
}): Promise<boolean>;
export interface PromptOptions {
    title: string;
    label?: string;
    value?: string;
    placeholder?: string;
    multiline?: boolean;
    okLabel?: string;
    hint?: string;
}
export declare function promptDialog({ title, label, value, placeholder, multiline, okLabel, hint }: PromptOptions): Promise<string | null>;
export interface Command {
    label: string; /** nome de um ícone do kit ou um emoji */
    icon?: string;
    hint?: string; /** segunda linha, apagada: o trecho achado, o caminho… */
    sub?: string; /** palavras que também acham o comando, sem aparecer */
    keywords?: string;
    group?: string;
    run?: () => void;
}
export interface PaletteOptions {
    commands?: Command[];
    placeholder?: string;
}
/**
 * openPalette({ commands: [{ label, icon?: 'home' | '📌', hint?, sub?, keywords?, group?, run() }], placeholder }).
 * ↑ ↓ navegam, Enter executa, Esc fecha. Filtra sem acento e sem diferenciar maiúsculas.
 */
export declare function openPalette({ commands, placeholder }?: PaletteOptions): void;
export type Params = Record<string, string>;
export type Screen = (view: HTMLElement, params: Params) => unknown;
export interface RouterOptions {
    notFound?: (view: HTMLElement, path: string) => unknown;
    onRoute?: (path: string) => void;
}
/**
 * createRouter(view, { '/painel': (view, params) => …, '/aula/:id': … }, { notFound, onRoute }) → { start(), go(path) }.
 * Marca .is-on no item da barra lateral cujo data-route é o primeiro segmento do caminho.
 */
export declare function createRouter(view: HTMLElement, routes: Record<string, Screen>, { notFound, onRoute }?: RouterOptions): {
    start(): void;
    go(path: string): void;
};
/**
 * Liga a barra de título e a barra lateral: Ctrl+\ recolhe a barra (ela aparece por cima ao encostar na borda esquerda),
 * Ctrl+K abre a paleta, Alt+← / Alt+→ voltam e avançam. Espera os ids do templates/app-shell.html.
 */
export declare function initShell({ commands, placeholder }?: PaletteOptions): {
    setCollapsed(collapsed: boolean): void;
    palette(): void;
};
