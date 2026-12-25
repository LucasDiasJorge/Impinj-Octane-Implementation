type Child = Node | string | number | null | undefined | false;
type Props = Record<string, unknown>;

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

function append(element: Element, children: Child[]): void {
  for (const child of children) {
    if (child !== null && child !== undefined && child !== false) {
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

export function byId<T extends HTMLElement>(id: string): T {
  const element = document.getElementById(id);
  if (!element) {
    throw new Error(`Elemento #${id} não existe na página.`);
  }
  return element as T;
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

  const active = document.activeElement;
  const focusKey = active instanceof HTMLElement && container.contains(active) ? active.dataset["key"] : undefined;

  container.replaceChildren();
  append(container, build());

  if (focusKey) {
    container.querySelector<HTMLElement>(`[data-key="${CSS.escape(focusKey)}"]`)?.focus({ preventScroll: true });
  }
}

export function button(label: string, onClick: () => void, props: Props = {}): HTMLButtonElement {
  return h("button", { type: "button", class: "button", ...props, onclick: onClick }, label);
}

export function emptyState(title: string, hint: string): HTMLElement {
  return h("div", { class: "empty" }, h("strong", {}, title), h("p", {}, hint));
}

export function table(headers: { label: string; numeric?: boolean }[], rows: HTMLTableRowElement[], label: string): HTMLElement {
  return h("div", { class: "table-scroll" },
    h("table", { "aria-label": label },
      h("thead", {}, h("tr", {}, ...headers.map(header =>
        h("th", { scope: "col", class: header.numeric ? "numeric" : undefined }, header.label)))),
      h("tbody", {}, ...rows)));
}

let toastTimer = 0;

export function toast(message: string, isError = false): void {
  const element = byId("toast");
  element.textContent = message;
  element.classList.toggle("error", isError);
  element.hidden = false;
  window.clearTimeout(toastTimer);
  toastTimer = window.setTimeout(() => { element.hidden = true; }, 5000);
}

/** Executa uma ação do usuário e mostra o erro em vez de engoli-lo. */
export async function run(action: () => Promise<void>): Promise<void> {
  try {
    await action();
  } catch (error) {
    toast(error instanceof Error ? error.message : String(error), true);
  }
}
