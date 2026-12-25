import type { Params } from "../../sinapse/sinapse.js";
import { api } from "../api.js";
import { h, loading, mount, partHead, type Child } from "../dom.js";
import { LIVE_INTERVAL, type Live } from "../screen.js";
import type { SectionName, SettingsView } from "../settings-types.js";
import { edgeStatus } from "./edge.js";
import { readerBadge } from "./overview.js";
import { appearancePanel } from "./settings/appearance.js";
import { edgeVersions, type EdgeVersions } from "./settings/edge-versions.js";
import { deliveryForm } from "./settings/delivery.js";
import { filterForm, generalForm, systemPanel } from "./settings/general.js";
import { insightsForm, presenceForm } from "./settings/numbers.js";
import { readersForm } from "./settings/readers.js";
import { hasDraft, sectionForm, type SectionForm } from "./settings/section.js";
import { zonesForm } from "./settings/zones.js";

interface Tab {
  path: string;
  label: string;
  keywords: string;
  lead: string;
  sections: SectionName[];
}

export const settingsLinks: Tab[] = [
  { path: "geral", label: "Geral", keywords: "site nome retenção banco versão", lead: "Nome da instalação, histórico e modo do filtro.", sections: ["general", "filter"] },
  { path: "leitores", label: "Leitores", keywords: "antena potência ip hostname portal edge remoto chave versão atualizar pacote", lead: "Quais leitores a plataforma conecta, e como cada um lê.", sections: ["readers"] },
  { path: "zonas", label: "Zonas", keywords: "fluxos expedição recebimento doca", lead: "O que cada antena representa no seu negócio.", sections: ["zones"] },
  { path: "presenca", label: "Presença", keywords: "entrada saída tempo relance", lead: "Quando uma tag chegou, saiu ou mudou de zona de verdade.", sections: ["presence"] },
  { path: "insights", label: "Insights", keywords: "alertas sensibilidade limites", lead: "O quanto a plataforma avisa, e com que rigor.", sections: ["insights"] },
  { path: "entrega", label: "Entrega", keywords: "api externa webhook url token", lead: "Para onde os eventos vão, com que credencial e em que ritmo.", sections: ["delivery"] },
  { path: "aparencia", label: "Aparência", keywords: "tema fonte cor escuro claro sépia", lead: "Tema, fonte e cor deste navegador.", sections: [] },
];

export function settingsScreen(view: HTMLElement, params: Params): Live | null {
  const tab = settingsLinks.find(link => link.path === params["secao"]) ?? settingsLinks[0]!;
  const tabs = h("nav", { class: "subnav", "aria-label": "Configurações" });
  const body = h("div", {}, loading());

  const drawTabs = () => mount(tabs, settingsLinks.map(link => link.sections.some(hasDraft)), () => settingsLinks.map(link =>
    h("a", {
      href: `#/configuracoes/${link.path}`, class: link === tab ? "is-on" : undefined, "aria-current": link === tab ? "page" : undefined,
    }, link.label, link.sections.some(hasDraft) && h("span", { class: "unsaved", title: "Alterações não salvas" }, h("span", { class: "sr-only" }, "com alterações não salvas")))));

  drawTabs();
  view.append(h("div", { class: "page page-settings" },
    partHead("Configurações", tab.label, tab.lead),
    h("div", { class: "split" }, tabs, h("div", { class: "split-body" }, body))));
  tabs.querySelector(".is-on")?.scrollIntoView({ block: "nearest", inline: "center" });

  if (tab.path === "aparencia") {
    body.replaceChildren(appearancePanel());
    return null;
  }

  let opened = false;
  const versions = edgeVersions(() => showReaderStates(body, versions));
  const open = async () => {
    const settings = await api.settings();
    opened = true;
    body.replaceChildren(...sections(tab, settings, drawTabs), ...tab.path === "leitores" ? [versions.element] : []);
  };

  return {
    every: LIVE_INTERVAL,
    refresh: async () => {
      // Depois de aberta, a tela é de quem está editando: só a situação dos leitores se atualiza.
      if (!opened) {
        await open();
      }
      if (tab.path === "leitores") {
        await showReaderStates(body, versions);
      }
    },
  };
}

function sections(tab: Tab, settings: SettingsView, onDraft: () => void): Node[] {
  const forms: HTMLElement[] = [];
  let current = settings;
  const extra = h("div", {});
  const drawExtra = () => mount(extra, current.system, () => tab.path === "geral" ? [systemPanel(current)] as Child[] : []);

  const add = <S extends SectionName, D>(form: SectionForm<S, D>) =>
    forms.push(sectionForm(form, settings, saved => { current = saved; drawExtra(); }, onDraft));

  switch (tab.path) {
    case "geral": add(generalForm); add(filterForm); break;
    case "leitores": add(readersForm); break;
    case "zonas": add(zonesForm); break;
    case "presenca": add(presenceForm); break;
    case "insights": add(insightsForm); break;
    case "entrega": add(deliveryForm); break;
  }
  drawExtra();
  return [...forms, extra];
}

async function showReaderStates(body: HTMLElement, versions: EdgeVersions): Promise<void> {
  const [{ readers, edges, now }, releases] = await Promise.all([api.overview(), api.releases()]);
  versions.show(edges, releases, now);
  for (const slot of body.querySelectorAll<HTMLElement>("[data-reader-state]")) {
    const reader = readers.find(item => item.id === slot.dataset["readerState"]);
    mount(slot, reader?.state ?? null, () => [reader && readerBadge(reader.state)]);
    slot.title = reader?.lastError ?? "";
  }
  for (const slot of body.querySelectorAll<HTMLElement>("[data-edge]")) {
    const id = slot.dataset["edge"]!;
    const edge = edges.find(item => item.readerId === id);
    const reader = readers.find(item => item.id === id);
    mount(slot, [edge, reader, now], () => edgeStatus(edge, reader, now, () => showReaderStates(body, versions)));
  }
}
