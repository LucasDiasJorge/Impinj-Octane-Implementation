import { append, h, type Child, type Props } from "./dom.js";

let sequence = 0;

export interface FieldOptions {
  label: string;
  hint?: Child;
  optional?: boolean;
  /** Caminho do campo na configuração do host, para receber a mensagem de erro dele. */
  path?: string;
  error?: string;
  wide?: boolean;
}

/** Rótulo em cima, controle, ajuda e erro embaixo, todos ligados para leitor de tela. */
export function field(options: FieldOptions, control: HTMLElement): HTMLElement {
  const id = `field-${++sequence}`;
  const target = control.matches("input, select, textarea") ? control : control.querySelector<HTMLElement>("input, select, textarea");
  const notes: string[] = [];

  if (target) {
    target.id = id;
  }
  if (options.path) {
    (target ?? control).dataset["path"] = options.path.toLowerCase();
  }

  const holder = h("div", { class: options.wide ? "field is-wide" : "field" },
    h("label", { for: id }, options.label, options.optional && h("span", { class: "faint" }, " (opcional)")), control);

  if (options.hint) {
    notes.push(`${id}-hint`);
    append(holder, [h("p", { class: "small faint", id: `${id}-hint` }, options.hint)]);
  }
  if (options.error) {
    notes.push(`${id}-error`);
    append(holder, [h("p", { class: "field-error", id: `${id}-error` }, options.error)]);
    target?.setAttribute("aria-invalid", "true");
  }
  if (target && notes.length > 0) {
    target.setAttribute("aria-describedby", notes.join(" "));
  }
  return holder;
}

export function textInput(value: string | undefined, onInput: (value: string) => void, props: Props = {}): HTMLInputElement {
  const input = h("input", { type: "text", autocomplete: "off", spellcheck: "false", ...props, oninput: () => onInput(input.value) });
  input.value = value ?? "";
  return input;
}

/** Campo vazio vira undefined; quem usa decide se isso é erro. */
export function numberInput(value: number | undefined, onInput: (value: number | undefined) => void, unit?: string, props: Props = {}): HTMLElement {
  const input = h("input", {
    type: "number", step: "any", ...props,
    oninput: () => onInput(input.value.trim() === "" || Number.isNaN(input.valueAsNumber) ? undefined : input.valueAsNumber),
  });
  input.value = value === undefined ? "" : String(value);
  return unit ? h("div", { class: "with-unit" }, input, h("span", { class: "unit" }, unit)) : input;
}

export interface Choice<T extends string> {
  value: T;
  label: string;
}

export function select<T extends string>(value: T, choices: Choice<T>[], onChange: (value: T) => void, props: Props = {}): HTMLSelectElement {
  const element = h("select", { ...props, onchange: () => onChange(element.value as T) },
    ...choices.map(choice => h("option", { value: choice.value }, choice.label)));
  element.value = value;
  return element;
}

export function check(label: Child, checked: boolean, onChange: (checked: boolean) => void, props: Props = {}): HTMLElement {
  const input = h("input", { type: "checkbox", ...props, onchange: () => onChange(input.checked) });
  input.checked = checked;
  return h("label", { class: "check" }, input, h("span", {}, label));
}

/** Escolha entre poucos modos, cada um com a consequência escrita. */
export function options<T extends string>(
  name: string, value: T, choices: (Choice<T> & { hint: string })[], onChange: (value: T) => void,
): HTMLElement {
  const group = h("div", { class: "perf-options", role: "radiogroup", "aria-label": name });
  const key = `options-${++sequence}`;

  for (const choice of choices) {
    const input = h("input", {
      type: "radio", name: key, value: choice.value,
      onchange: () => {
        for (const item of group.children) {
          item.classList.toggle("is-on", item.contains(input));
        }
        onChange(choice.value);
      },
    });
    input.checked = choice.value === value;
    group.append(h("label", { class: input.checked ? "perf-option is-on" : "perf-option" }, input,
      h("span", { class: "perf-option-text" }, h("b", {}, choice.label), h("span", { class: "small muted" }, choice.hint))));
  }
  return group;
}
