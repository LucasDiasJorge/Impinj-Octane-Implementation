import { button, empty, h, panel, table, type Child } from "../../dom.js";
import { field, select, textInput } from "../../fields.js";
import type { SettingsView, ZoneKind } from "../../settings-types.js";
import type { SectionContext, SectionForm } from "./section.js";

interface ZoneDraft {
  /** Identidade no formulário, para o nome poder mudar sem perder as antenas e os fluxos. */
  key: string;
  name: string;
  kind: ZoneKind;
}

interface FlowDraft {
  name: string;
  from: string;
  to: string;
}

interface Draft {
  zones: ZoneDraft[];
  /** Origem ("leitor:antena" ou "leitor:*") para a chave da zona. */
  sources: Map<string, string>;
  flows: FlowDraft[];
}

let sequence = 0;
const nextKey = () => `zona-${++sequence}`;

function toDraft(view: SettingsView): Draft {
  const zones = Object.entries(view.zones.zones).map(([name, zone]) => ({ key: nextKey(), name, kind: zone.kind, sources: zone.sources }));
  const find = (name: string) => zones.find(zone => zone.name.toLowerCase() === name.toLowerCase())?.key ?? name;

  return {
    zones: zones.map(({ key, name, kind }) => ({ key, name, kind })),
    sources: new Map(zones.flatMap(zone => zone.sources.map(source => [normalize(source, view), zone.key] as const))),
    flows: view.zones.flows.map(flow => ({ name: flow.name, from: find(flow.from), to: find(flow.to) })),
  };
}

/** O host não diferencia maiúsculas; a tabela usa o nome como está no cadastro de leitores. */
function normalize(source: string, view: SettingsView): string {
  const [reader, antenna] = split(source);
  const known = Object.keys(view.readers).find(id => id.toLowerCase() === reader.toLowerCase());
  return `${known ?? reader}:${antenna}`;
}

function split(source: string): [reader: string, antenna: string] {
  const separator = source.lastIndexOf(":");
  return [source.slice(0, separator).trim(), source.slice(separator + 1).trim()];
}

export const zonesForm: SectionForm<"zones", Draft> = {
  section: "zones",
  subject: "A divisão em zonas e fluxos",
  toDraft,
  toInput: draft => {
    const name = (key: string) => draft.zones.find(zone => zone.key === key)?.name.trim() ?? key;
    return {
      zones: Object.fromEntries(draft.zones.map(zone => [zone.name.trim(), {
        kind: zone.kind,
        sources: [...draft.sources].filter(([, key]) => key === zone.key).map(([source]) => source),
      }])),
      flows: draft.flows.map(flow => ({ name: flow.name.trim(), from: name(flow.from), to: name(flow.to) })),
    };
  },
  check: draft => {
    const errors = new Map<string, string>();
    const seen = new Set<string>();
    for (const zone of draft.zones) {
      const name = zone.name.trim().toLowerCase();
      if (name === "") {
        errors.set("zones:", "Dê um nome à zona.");
      } else if (seen.has(name)) {
        errors.set(`zones:${name}`, "Já existe uma zona com este nome.");
      }
      seen.add(name);
    }
    return errors;
  },
  body: context => [zonesPanel(context), sourcesPanel(context), flowsPanel(context)],
};

function zonesPanel(context: SectionContext<Draft>): HTMLElement {
  const { draft, touch, redraw, error } = context;

  const add = () => {
    draft.zones.push({ key: nextKey(), name: `zona-${draft.zones.length + 1}`, kind: "transit" });
    redraw();
  };
  const remove = (zone: ZoneDraft) => {
    draft.zones.splice(draft.zones.indexOf(zone), 1);
    draft.sources = new Map([...draft.sources].filter(([, key]) => key !== zone.key));
    draft.flows = draft.flows.filter(flow => flow.from !== zone.key && flow.to !== zone.key);
    redraw();
  };

  return panel("Zonas", "Os lugares do seu negócio. Tag parada é normal em armazenagem e vira aviso em passagem.", [],
    draft.zones.length === 0 && empty("map", "Nenhuma zona", "Sem zonas, cada leitor é tratado como um lugar só.", null, true),
    ...draft.zones.map(zone => h("div", { class: "item-row" },
      field({ label: "Nome", path: `Zones:${zone.name.trim()}`, error: error(`Zones:${zone.name.trim()}`) },
        textInput(zone.name, value => { zone.name = value; touch(); }, { maxlength: 64, "data-key": `name-${zone.key}`, onchange: redraw })),
      field({ label: "Tipo" }, select<ZoneKind>(zone.kind, [
        { value: "transit", label: "Passagem" },
        { value: "storage", label: "Armazenagem" },
      ], value => { zone.kind = value; touch(); })),
      button("Remover", () => remove(zone), { class: "btn btn-ghost btn-danger btn-sm", "data-key": `remove-${zone.key}`, "aria-label": `Remover a zona ${zone.name}` }))),
    button("Adicionar zona", add, { "data-key": "add-zone" }));
}

/** Uma linha por antena, uma zona por linha: não há como dar a mesma antena a duas zonas. */
function sourcesPanel(context: SectionContext<Draft>): HTMLElement {
  const { draft, view, touch, error } = context;
  const readers = Object.entries(view.readers);
  const known = new Set(readers.flatMap(([id, reader]) => ["*", ...antennasOf(reader.antennas)].map(antenna => `${id}:${antenna}`)));
  const orphans = [...draft.sources.keys()].filter(source => !known.has(source));

  const picker = (source: string, none: string, label: string) => select(draft.sources.get(source) ?? "", [
    { value: "", label: none },
    ...draft.zones.map(zone => ({ value: zone.key, label: zone.name || "Zona sem nome" })),
  ], value => {
    value ? draft.sources.set(source, value) : draft.sources.delete(source);
    touch();
  }, { class: "zone-select", "aria-label": label, "data-key": `source-${source}` });

  const rows = [
    ...readers.flatMap(([id, reader]) => [
      sourceRow(id, "Todas as antenas", picker(`${id}:*`, `Sem zona (usa “${id}”)`, `Zona de ${id}, todas as antenas`)),
      ...antennasOf(reader.antennas).map(antenna =>
        sourceRow("", `Antena ${antenna}`, picker(`${id}:${antenna}`, "Segue a linha de todas", `Zona de ${id}, antena ${antenna}`))),
    ]),
    ...orphans.map(source => {
      const [reader, antenna] = split(source);
      return sourceRow(reader, antenna === "*" ? "Todas as antenas" : `Antena ${antenna}`,
        h("div", {}, picker(source, "Remover", `Zona de ${source}`), h("p", { class: "note-warn small" }, "Este leitor ou antena não está ligado.")));
    }),
  ];
  const problem = error("Zones");

  return panel("Onde cada antena fica", null, [],
    problem && h("p", { class: "field-error" }, problem),
    rows.length === 0
      ? h("p", { class: "muted" }, "Cadastre um leitor para distribuir as antenas. ", h("a", { href: "#/configuracoes/leitores" }, "Ir para Leitores"))
      : table([{ label: "Leitor" }, { label: "Antena" }, { label: "Zona" }], rows, "Zona de cada antena"));
}

function antennasOf(antennas: number[]): string[] {
  return (antennas.length === 0 ? [1] : antennas).map(String);
}

function sourceRow(reader: string, antenna: string, control: Child): HTMLTableRowElement {
  return h("tr", {}, h("td", {}, reader && h("b", {}, reader)), h("td", { class: "nowrap" }, antenna), h("td", {}, control));
}

function flowsPanel({ draft, touch, redraw, error }: SectionContext<Draft>): HTMLElement {
  const choices = [{ value: "", label: "Escolha a zona" }, ...draft.zones.map(zone => ({ value: zone.key, label: zone.name || "Zona sem nome" }))];
  const withMissing = (key: string) => choices.some(choice => choice.value === key) ? choices : [...choices, { value: key, label: `${key} (não existe)` }];

  return panel("Fluxos", "Dão nome à passagem de uma zona para outra, como “Expedição”.", [],
    draft.zones.length < 2 && h("p", { class: "muted" }, "Um fluxo precisa de duas zonas."),
    ...draft.flows.map((flow, index) => h("div", { class: "item-row is-flow" },
      field({ label: "Nome", path: `Flows:${index}:Name`, error: error(`Flows:${index}:Name`) },
        textInput(flow.name, value => { flow.name = value; touch(); }, { maxlength: 64, placeholder: "Expedição" })),
      field({ label: "De", path: `Flows:${index}:From`, error: error(`Flows:${index}:From`) },
        select(flow.from, withMissing(flow.from), value => { flow.from = value; touch(); })),
      field({ label: "Para", path: `Flows:${index}:To`, error: error(`Flows:${index}:To`) },
        select(flow.to, withMissing(flow.to), value => { flow.to = value; touch(); })),
      button("Remover", () => {
        draft.flows.splice(index, 1);
        redraw();
      }, { class: "btn btn-ghost btn-danger btn-sm", "data-key": `remove-flow-${index}`, "aria-label": `Remover o fluxo ${flow.name}` }))),
    draft.zones.length >= 2 && button("Adicionar fluxo", () => {
      draft.flows.push({ name: "", from: "", to: "" });
      redraw();
    }, { "data-key": "add-flow" }));
}
