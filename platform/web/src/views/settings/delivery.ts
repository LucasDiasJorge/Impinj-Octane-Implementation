import { toast } from "../../../sinapse/sinapse.js";
import { api } from "../../api.js";
import { button, h, panel, run } from "../../dom.js";
import { check, field, numberInput, options, textInput } from "../../fields.js";
import { eventType } from "../../format.js";
import type { DeliveryInput } from "../../settings-types.js";
import { missingNumbers, type SectionContext, type SectionForm } from "./section.js";

const TAG_EVENTS = ["tag.entered", "tag.moved", "tag.departed"];
const LIMITS = ["batchSize", "timeoutSeconds", "maxBackoffSeconds", "maxPending"] as const;

interface HeaderDraft {
  name: string;
  /** Indefinido num cabeçalho já guardado quer dizer "mantenha o valor". */
  value?: string;
  stored: boolean;
}

type Draft = Omit<DeliveryInput, "headers" | "signingSecret" | (typeof LIMITS)[number]> & {
  headers: HeaderDraft[];
  signingSecret?: string;
  limits: Record<(typeof LIMITS)[number], number | undefined>;
};

const path = (name: string) => `Delivery:${name}`;

function toInput({ headers, limits, ...rest }: Draft): DeliveryInput {
  return {
    ...rest,
    ...(limits as Record<(typeof LIMITS)[number], number>),
    headers: headers.map(({ name, value }) => ({ name: name.trim(), value })),
  };
}

export const deliveryForm: SectionForm<"delivery", Draft> = {
  section: "delivery",
  subject: "A entrega à API externa",
  toDraft: ({ delivery }) => ({
    enabled: delivery.enabled,
    url: delivery.url,
    format: delivery.format,
    eventTypes: delivery.eventTypes.length === 0 ? [...TAG_EVENTS] : [...delivery.eventTypes],
    headers: delivery.headerNames.map(name => ({ name, stored: true })),
    limits: {
      batchSize: delivery.batchSize, timeoutSeconds: delivery.timeoutSeconds,
      maxBackoffSeconds: delivery.maxBackoffSeconds, maxPending: delivery.maxPending,
    },
  }),
  toInput,
  check: draft => {
    const errors = missingNumbers(LIMITS.map(name => [path(name), draft.limits[name]]));
    if (draft.format === "events" && draft.eventTypes.length === 0) {
      errors.set("delivery:eventtypes", "Escolha pelo menos um evento, ou pause a entrega.");
    }
    return errors;
  },
  body: context => [destination(context), credentials(context), limits(context)],
  actions: ({ draft }) => [button("Testar entrega", () => void run(async () => {
    const result = await api.testDelivery(toInput(draft));
    toast(`${result.message} (${result.milliseconds} ms)`, { type: result.ok ? "ok" : "error", timeout: result.ok ? 4_500 : 0 });
  }), { "data-key": "test", title: "Envia um evento de exemplo de verdade, com reason = test, usando o que está na tela" })],
};

function destination({ draft, view, touch, redraw, error }: SectionContext<Draft>): HTMLElement {
  const types = error(path("EventTypes"));

  return panel("Destino", "Para onde os eventos vão. Se a API cair, eles esperam em disco e saem em ordem quando ela voltar.", [],
    check("Entregar os eventos", draft.enabled, checked => { draft.enabled = checked; touch(); }),
    h("p", { class: "small muted" }, "Desligada, a entrega para sem perder o endereço. Os eventos desse intervalo ficam no histórico, mas não são enviados depois."),
    field({ label: "Endereço da API externa", path: path("Url"), error: error(path("Url")), hint: "Recebe um POST em JSON. Vazio desliga a entrega." },
      textInput(draft.url, value => { draft.url = value.trim() || undefined; touch(); }, { type: "url", inputmode: "url", placeholder: "https://api.exemplo.com/rfid" })),
    h("p", { class: "field-label" }, "Formato"),
    options<DeliveryInput["format"]>("Formato", draft.format, [
      { value: "events", label: "Eventos completos", hint: "Lote com tipo, zona, fluxo, permanência e identidade da tag." },
      { value: "legacy", label: "Compatível com o structured", hint: "Só epc, antenna e timestamp, em data. Envia entradas e mudanças de zona." },
    ], value => { draft.format = value; redraw(); }),
    draft.format === "events" && h("fieldset", { class: "checks" }, h("legend", {}, "Eventos enviados"),
      ...view.choices.eventTypes.map(type => check(eventType(type), draft.eventTypes.includes(type), checked => {
        draft.eventTypes = checked ? [...draft.eventTypes, type] : draft.eventTypes.filter(item => item !== type);
        touch();
      }, { "data-path": "delivery:eventtypes", "aria-invalid": types ? "true" : undefined })),
      types && h("p", { class: "field-error" }, types)));
}

function credentials(context: SectionContext<Draft>): HTMLElement {
  const { draft, view, touch, redraw, error } = context;
  const hasSecret = view.delivery.hasSigningSecret;

  return panel("Credenciais", "Os valores guardados nunca voltam para esta tela. Se o endereço mudar de servidor, informe de novo.", [],
    ...draft.headers.map((header, index) => headerRow(header, index, context)),
    button("Adicionar cabeçalho", () => {
      draft.headers.push({ name: draft.headers.length === 0 ? "Authorization" : "", value: "", stored: false });
      redraw();
    }, { "data-key": "add-header" }),
    h("div", { class: "block" }),
    field({
      label: "Segredo da assinatura", optional: true, path: path("SigningSecret"), error: error(path("SigningSecret")),
      hint: "Com ele, cada entrega leva o cabeçalho X-Rfid-Signature (HMAC-SHA256), e a sua API confere que veio daqui.",
    }, hasSecret && draft.signingSecret === undefined
      ? stored(() => { draft.signingSecret = ""; redraw(); }, "secret", "Trocar ou remover")
      : textInput(draft.signingSecret, value => { draft.signingSecret = value; touch(); }, {
          type: "password", autocomplete: "new-password", placeholder: hasSecret ? "Vazio remove a assinatura" : "", "data-key": "secret-input",
        })));
}

function headerRow(header: HeaderDraft, index: number, { draft, touch, redraw, error }: SectionContext<Draft>): HTMLElement {
  const full = path(`Headers:${header.name.trim()}`);
  const keeps = header.stored && header.value === undefined;

  return h("div", { class: "item-row" },
    field({ label: "Cabeçalho", path: full, error: error(full) },
      textInput(header.name, value => { header.name = value; touch(); }, { readonly: keeps, "data-key": `header-${index}` })),
    field({ label: "Valor" }, keeps
      ? stored(() => { header.value = ""; redraw(); }, `value-${index}`, "Trocar")
      : textInput(header.value, value => { header.value = value; touch(); }, { type: "password", autocomplete: "new-password", "data-key": `value-input-${index}` })),
    button("Remover", () => {
      draft.headers.splice(index, 1);
      redraw();
    }, { class: "btn btn-ghost btn-danger btn-sm", "data-key": `remove-header-${index}`, "aria-label": `Remover o cabeçalho ${header.name}` }));
}

function stored(replace: () => void, key: string, label: string): HTMLElement {
  return h("div", { class: "row stored" }, h("span", { class: "muted" }, "Valor guardado"),
    button(label, replace, { class: "btn btn-sm", "data-key": `replace-${key}` }));
}

function limits({ draft, touch, error }: SectionContext<Draft>): HTMLElement {
  const number = (name: (typeof LIMITS)[number], label: string, unit: string, hint: string) =>
    field({ label, hint, path: path(name), error: error(path(name)) },
      numberInput(draft.limits[name], value => { draft.limits[name] = value; touch(); }, unit, { min: 1, step: 1 }));

  return panel("Ritmo e limites", "Os padrões servem para a maioria das APIs.", [],
    h("div", { class: "field-grid wide-fields" },
      number("batchSize", "Eventos por envio", "eventos", "Tamanho máximo de cada lote."),
      number("timeoutSeconds", "Esperar resposta por", "s", "Depois disso, conta como falha e tenta de novo."),
      number("maxBackoffSeconds", "Espera máxima entre tentativas", "s", "A cada falha a espera dobra, até este teto."),
      number("maxPending", "Fila máxima em disco", "eventos", "Acima disso, os mais antigos são descartados.")));
}
