import { SafeHtml, icon as kitIcon, toast, type IconName } from "../sinapse/sinapse.js";

export type Child = Node | SafeHtml | string | number | null | undefined | false;
export type Props = Record<string, unknown>;

const SVG_NS = "http://www.w3.org/2000/svg";

function apply(element: Element, props: Props, children: Child[]): void {
  for (const [name, value] of Object.entries(props)) {
    if (value === undefined || value === null || value === false) {
      continue;
    }
    if (name.startsWith("on") && typeof value === "function") {
      element.addEventListener(name.slice(2).toLowerCase(), value as EventListener);
    } else {
      element.setAttribute(name, value === true ? "" : String(value));
    }
  }
  append(element, children);
}

export function append(element: Element, children: Child[]): void {
  for (const child of children) {
    if (child === null || child === undefined || child === false) {
      continue;
    }
    if (child instanceof SafeHtml) {
      element.insertAdjacentHTML("beforeend", child.value);
    } else {
      // Texto vira nó de texto, nunca HTML: EPCs e mensagens de erro vêm de fora.
      element.append(child instanceof Node ? child : String(child));
    }
  }
}

export function h<K extends keyof HTMLElementTagNameMap>(
  tag: K, props: Props = {}, ...children: Child[]
): HTMLElementTagNameMap[K] {
  const element = document.createElement(tag);
  apply(element, props, children);
  return element;
}

export function s<K extends keyof SVGElementTagNameMap>(
  tag: K, props: Props = {}, ...children: Child[]
): SVGElementTagNameMap[K] {
  const element = document.createElementNS(SVG_NS, tag);
  apply(element, props, children);
  return element;
}

/** Ícones que o kit não tem, no mesmo traço (linha, 24×24). */
const EXTRA_ICONS = {
  tag: '<path d="M4 12V5.5a1.5 1.5 0 0 1 1.5-1.5H12l8 8-8 8z"/><path d="M8.5 8.5h.01"/>',
  chart: '<path d="M5 20V11M12 20V4M19 20v-6"/>',
  enter: '<path d="M14 4h4.5a1.5 1.5 0 0 1 1.5 1.5v13a1.5 1.5 0 0 1-1.5 1.5H14M4 12h11m0 0-4-4m4 4-4 4"/>',
  exit: '<path d="M10 4H5.5A1.5 1.5 0 0 0 4 5.5v13A1.5 1.5 0 0 0 5.5 20H10M9 12h11m0 0-4-4m4 4-4 4"/>',
  move: '<path d="M4 8h15m0 0-3.5-3.5M19 8l-3.5 3.5M20 16H5m0 0 3.5-3.5M5 16l3.5 3.5"/>',
  waves: '<circle cx="12" cy="12" r="1.5"/><path d="M8.5 15.5a5 5 0 0 1 0-7M15.5 8.5a5 5 0 0 1 0 7M5.7 18.3a9 9 0 0 1 0-12.6M18.3 5.7a9 9 0 0 1 0 12.6"/>',
};

export type Icon = IconName | keyof typeof EXTRA_ICONS;

export function icon(name: Icon): Child {
  return name in EXTRA_ICONS
    ? new SafeHtml(`<svg class="icon" viewBox="0 0 24 24" aria-hidden="true">${EXTRA_ICONS[name as keyof typeof EXTRA_ICONS]}</svg>`)
    : kitIcon(name);
}

const rendered = new WeakMap<Element, string>();

/**
 * Redesenha o conteúdo só quando os dados mudam, e devolve o foco ao mesmo controle.
 * Sem isso, a atualização periódica roubaria o foco de quem usa teclado.
 */
export function mount(container: Element, data: unknown, build: () => Child[]): void {
  const fingerprint = JSON.stringify(data);
  if (rendered.get(container) === fingerprint) {
    return;
  }
  rendered.set(container, fingerprint);
  replace(container, build());
}

/** Troca o conteúdo mantendo o foco no controle com a mesma data-key. */
export function replace(container: Element, children: Child[]): void {
  const active = document.activeElement;
  const focusKey = active instanceof HTMLElement && container.contains(active) ? active.dataset["key"] : undefined;

  container.replaceChildren();
  append(container, children);

  if (focusKey) {
    container.querySelector<HTMLElement>(`[data-key="${CSS.escape(focusKey)}"]`)?.focus({ preventScroll: true });
  }
}

export function button(label: Child, onClick: () => void, props: Props = {}): HTMLButtonElement {
  return h("button", { type: "button", class: "btn", ...props, onclick: onClick }, label);
}

export function iconButton(name: Icon, label: string, onClick: () => void, props: Props = {}): HTMLButtonElement {
  return h("button", { type: "button", class: "icon-btn", title: label, "aria-label": label, ...props, onclick: onClick }, icon(name));
}

export function pageHead(title: string, lead: Child, ...actions: Child[]): HTMLElement {
  return h("header", { class: "page-head" },
    h("div", { class: "grow" }, h("h1", {}, title), h("p", { class: "muted" }, lead)),
    actions.some(Boolean) && h("div", { class: "row row-wrap" }, ...actions));
}

/** Título de uma parte (um relatório, uma seção das configurações), com a área dela em cima. */
export function partHead(area: string, title: string, lead: string): HTMLElement {
  const head = pageHead(title, lead);
  head.firstElementChild?.prepend(h("p", { class: "crumb" }, area));
  return head;
}

export function panel(title: string, hint: Child, actions: Child[], ...body: Child[]): HTMLElement {
  return h("section", { class: "panel" },
    h("div", { class: "panel-head" },
      h("div", { class: "grow" }, h("h2", {}, title), hint && h("p", { class: "panel-hint" }, hint)),
      actions.some(Boolean) && h("div", { class: "row" }, ...actions)),
    ...body);
}

export function empty(name: Icon, title: string, hint: string, action?: Child, small = false): HTMLElement {
  return h("div", { class: small ? "empty small-empty" : "empty" },
    h("div", { class: "empty-icon" }, icon(name)), h("h3", {}, title), h("p", { class: "muted" }, hint), action);
}

/** Blocos no lugar do conteúdo que vem: a tela não pula quando ele chega. */
export function loading(): HTMLElement {
  return h("div", { class: "skeleton", role: "status" }, h("span", { class: "sr-only" }, "Carregando"), h("i", {}), h("i", {}), h("i", {}));
}

/** Busca com ícone. A tecla / leva até ela (ver main.ts). */
export function searchBox(placeholder: string, label: string, value: string, onInput: (value: string) => void, props: Props = {}): HTMLElement {
  const input = h("input", {
    type: "search", placeholder, "aria-label": label, autocomplete: "off", spellcheck: "false", "aria-keyshortcuts": "/", ...props,
    oninput: () => onInput(input.value),
  });
  input.value = value;
  return h("div", { class: "search" }, icon("search"), input, h("kbd", { "aria-hidden": "true" }, "/"));
}

export type Tone = "ok" | "warn" | "danger" | "accent" | "idle";

const BADGES: Record<Tone, { style: string; icon: Icon }> = {
  ok: { style: "badge-done", icon: "check" },
  warn: { style: "badge-doing", icon: "alert" },
  danger: { style: "badge-danger", icon: "alert" },
  accent: { style: "badge-accent", icon: "info" },
  idle: { style: "", icon: "clock" },
};

/** Estado com ícone e texto, para nunca depender só da cor. */
export function badge(tone: Tone, label: string): HTMLElement {
  return h("span", { class: `badge ${BADGES[tone].style}` }, icon(BADGES[tone].icon), label);
}

export interface Header {
  label: string;
  numeric?: boolean;
  /** Rótulo só para leitor de tela, como na coluna de ações. */
  hidden?: boolean;
}

export function table(headers: Header[], rows: HTMLTableRowElement[], label: string): HTMLElement {
  return h("div", { class: "table-wrap", tabindex: 0, role: "region", "aria-label": label },
    h("table", { class: "table" },
      h("thead", {}, h("tr", {}, ...headers.map(header =>
        h("th", { scope: "col", class: header.numeric ? "num" : undefined },
          header.hidden ? h("span", { class: "sr-only" }, header.label) : header.label)))),
      h("tbody", {}, ...rows)));
}

export function kpi(label: string, value: Child, note: Child, trend: "" | "up" | "down" = "", chart?: Child): HTMLElement {
  return h("div", { class: `wk-kpi${trend ? ` is-${trend}` : ""}` },
    h("span", { class: "wk-kpi-label" }, label),
    h("span", { class: "wk-kpi-value" }, h("span", {}, value), chart),
    h("span", { class: "wk-kpi-sub" }, note));
}

export function pills<T extends string>(
  label: string, options: { value: T; label: string; count?: string }[], selected: T, onSelect: (value: T) => void,
): HTMLElement {
  return h("div", { class: "pills", role: "group", "aria-label": label }, ...options.map(option =>
    h("button", {
      type: "button", class: option.value === selected ? "pill is-on" : "pill", "data-key": `pill-${option.value}`,
      "aria-pressed": String(option.value === selected), onclick: () => onSelect(option.value),
    }, option.label, option.count !== undefined && h("em", {}, option.count))));
}

export function showError(error: unknown): void {
  toast(error instanceof Error ? error.message : String(error), { type: "error", timeout: 0 });
}

/** Executa uma ação do usuário e mostra o erro em vez de engoli-lo. */
export async function run(action: () => Promise<void>): Promise<void> {
  try {
    await action();
  } catch (error) {
    showError(error);
  }
}
