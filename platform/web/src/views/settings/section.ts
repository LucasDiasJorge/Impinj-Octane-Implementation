import { confirmDialog, toast } from "../../../sinapse/sinapse.js";
import { api, ApiError } from "../../api.js";
import { badge, button, h, replace, run, type Child } from "../../dom.js";
import { fullMoment } from "../../format.js";
import type { SectionInputs, SectionName, SettingsView } from "../../settings-types.js";

/** O que o corpo de uma seção usa para se desenhar. */
export interface SectionContext<D> {
  draft: D;
  view: SettingsView;
  /** Avisa que algo mudou, sem redesenhar: quem digita não perde o cursor. */
  touch: () => void;
  /** Redesenha depois de incluir, remover ou trocar o tipo de um item. */
  redraw: () => void;
  /** Mensagem do host para um campo, como "Readers:portal:Hostname". */
  error: (path: string) => string | undefined;
}

export interface SectionForm<S extends SectionName, D> {
  section: S;
  /** O que volta ao arquivo, na frase do diálogo. */
  subject: string;
  toDraft: (view: SettingsView) => D;
  toInput: (draft: D) => SectionInputs[S];
  /** Problemas que o host não tem como ver, por campo. */
  check?: (draft: D) => Map<string, string>;
  body: (context: SectionContext<D>) => Child[];
  /** Botões extras ao lado de Salvar. */
  actions?: (context: SectionContext<D>) => Child[];
}

/** Alterações ainda não salvas sobrevivem à troca de aba e de tela. */
const drafts = new Map<SectionName, unknown>();

export function hasDraft(section: SectionName): boolean {
  return drafts.has(section);
}

window.addEventListener("beforeunload", event => {
  if (drafts.size > 0) {
    event.preventDefault();
  }
});

/** Uma seção: corpo, erros junto dos campos, salvar, descartar e voltar ao arquivo. */
export function sectionForm<S extends SectionName, D>(
  form: SectionForm<S, D>, initial: SettingsView, onSaved: (view: SettingsView) => void, onDraft: () => void,
): HTMLElement {
  let view = initial;
  let draft = (drafts.get(form.section) as D | undefined) ?? form.toDraft(view);
  let errors: ReadonlyMap<string, string> = new Map();
  let shown = new Set<string>();

  const holder = h("form", {
    novalidate: true, class: "section-form",
    onsubmit: (event: Event) => { event.preventDefault(); void run(save); },
  });
  const footer = h("div", { class: "form-actions" });

  const context = (): SectionContext<D> => ({
    draft,
    view,
    touch,
    redraw: () => { touch(); draw(); },
    error: path => {
      const key = path.toLowerCase();
      if (errors.has(key)) {
        shown.add(key);
      }
      return errors.get(key);
    },
  });

  const touch = () => {
    if (!drafts.has(form.section)) {
      drafts.set(form.section, draft);
      drawFooter();
      onDraft();
    }
  };

  const draw = () => {
    shown = new Set();
    const body = h("div", {}, ...form.body(context()));
    const loose = [...errors].filter(([path]) => !shown.has(path)).map(([, message]) => message);
    replace(holder, [
      loose.length > 0 && h("div", { class: "callout callout-danger", role: "alert" }, h("b", {}, "Falta corrigir: "), loose.join(" ")),
      body, footer,
    ]);
    drawFooter();
  };

  const drawFooter = () => {
    const changed = drafts.has(form.section);
    const origin = view.origins[form.section];
    footer.classList.toggle("is-dirty", changed);
    replace(footer, [
      h("button", { type: "submit", class: "btn btn-primary", disabled: !changed, "data-key": "save" }, "Salvar"),
      changed && button("Descartar alterações", discard, { class: "btn btn-ghost", "data-key": "discard" }),
      ...(form.actions?.(context()) ?? []),
      h("span", { class: "spacer" }),
      changed ? badge("warn", "Alterações não salvas")
        : origin.fromPanel && h("span", { class: "small muted" }, `Alterado aqui em ${origin.updatedAt ? fullMoment(origin.updatedAt) : "–"}`),
      !changed && origin.fromPanel && button("Voltar ao arquivo", () => void run(reset), {
        class: "btn btn-ghost", "data-key": "reset", title: "Descarta o que foi salvo aqui e usa o appsettings.json",
      }),
    ]);
  };

  const settle = (next: SettingsView) => {
    drafts.delete(form.section);
    view = next;
    draft = form.toDraft(next);
    errors = new Map();
    draw();
    onDraft();
    onSaved(next);
  };

  const discard = () => settle(view);

  const save = async () => {
    const found = form.check?.(draft) ?? new Map<string, string>();
    if (found.size > 0) {
      fail(found);
      return;
    }
    try {
      settle(await api.saveSection(form.section, form.toInput(draft)));
      toast("Salvo. Já está valendo.", { type: "ok" });
    } catch (error) {
      if (!(error instanceof ApiError) || error.status !== 400) {
        throw error;
      }
      fail(error.fields);
    }
  };

  const fail = (found: Map<string, string> | ReadonlyMap<string, string>) => {
    errors = found;
    draw();
    const invalid = holder.querySelector<HTMLElement>("[aria-invalid=true]");
    (invalid ?? holder).scrollIntoView({ block: "center" });
    invalid?.focus({ preventScroll: true });
  };

  const reset = async () => {
    const confirmed = await confirmDialog(`${form.subject} volta ao que está no arquivo de configuração. O que foi salvo aqui se perde.`,
      { title: "Voltar ao arquivo?", okLabel: "Voltar ao arquivo", danger: true });
    if (confirmed) {
      settle(await api.resetSection(form.section));
      toast("Esta parte voltou ao arquivo.", { type: "ok" });
    }
  };

  draw();
  return holder;
}

/** Números vazios não têm como ser enviados; aponta cada um antes de salvar. */
export function missingNumbers(fields: [path: string, value: number | undefined][]): Map<string, string> {
  return new Map(fields.filter(([, value]) => value === undefined).map(([path]) => [path.toLowerCase(), "Preencha com um número."]));
}
