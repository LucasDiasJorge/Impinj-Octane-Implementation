import { h, panel, type Child } from "../../dom.js";
import { field, numberInput, options, textInput } from "../../fields.js";
import { bytes, fullMoment } from "../../format.js";
import type { FilterSettings, SettingsView } from "../../settings-types.js";
import type { RuleAction } from "../../types.js";
import { missingNumbers, type SectionForm } from "./section.js";

export const generalForm: SectionForm<"general", { site: string; retentionDays: number | undefined }> = {
  section: "general",
  subject: "O nome e a retenção",
  toDraft: view => ({ ...view.general }),
  toInput: ({ site, retentionDays }) => ({ site: site.trim(), retentionDays: retentionDays ?? 0 }),
  check: draft => missingNumbers([["Storage:RetentionDays", draft.retentionDays]]),
  body: ({ draft, touch, error }) => [
    panel("Instalação", null, [],
      field({ label: "Nome da instalação", path: "Site", error: error("Site"), hint: "Vai em cada entrega, para a API externa saber de onde veio." },
        textInput(draft.site, value => { draft.site = value; touch(); }, { maxlength: 64 })),
      field({
        label: "Guardar o histórico por", path: "Storage:RetentionDays", error: error("Storage:RetentionDays"),
        hint: "Eventos e contagens mais antigos são apagados do banco. Os relatórios só alcançam até aqui.",
      }, numberInput(draft.retentionDays, value => { draft.retentionDays = value; touch(); }, "dias", { min: 1, max: 3650 }))),
  ],
};

export const filterForm: SectionForm<"filter", FilterSettings> = {
  section: "filter",
  subject: "O modo do filtro",
  toDraft: view => ({ ...view.filter }),
  toInput: draft => draft,
  body: ({ draft, touch }) => [
    panel("Tags sem regra", "O que o filtro faz quando nenhuma regra combina com a tag.", [],
      options<RuleAction>("Tags sem regra", draft.defaultAction, [
        { value: "allow", label: "Aceitar", hint: "Tudo passa, menos o que uma regra ignorar. É o normal." },
        { value: "ignore", label: "Ignorar", hint: "Lista de permissão: só passa o que uma regra permitir." },
      ], value => { draft.defaultAction = value; touch(); })),
  ],
};

/** Só leitura: mudam no arquivo e pedem reinício. */
export function systemPanel({ system }: SettingsView): Child {
  const rows: [string, Child][] = [
    ["Versão", system.version],
    ["Plataforma", system.runtime],
    ["Ambiente", system.environment],
    ["No ar desde", fullMoment(system.startedAt)],
    ["Banco de dados", `${system.databasePath} (${bytes(system.databaseBytes)})`],
    ["Endereço", location.origin],
    ["Chave da API", system.hasApiKey ? "Configurada" : "Sem chave: a API só atende a própria máquina"],
  ];
  return panel("Serviço", "Estes dados vêm do appsettings.json e só mudam por lá, com reinício.", [],
    h("dl", { class: "ws-status" }, ...rows.flatMap(([label, value]) => [h("dt", {}, label), h("dd", {}, value)])));
}
