import { applyTheme, createRouter, html, initAppearance, initShell, need, openDialog, type Command, type Params } from "../sinapse/sinapse.js";
import { api, ApiError, hasApiKey, saveApiKey } from "./api.js";
import { append, button, empty, h, icon, type Icon } from "./dom.js";
import { plural, time } from "./format.js";
import type { Live, Screen } from "./screen.js";
import type { Overview } from "./types.js";
import { eventsScreen } from "./views/events.js";
import { insightsScreen } from "./views/insights.js";
import { overviewScreen } from "./views/overview.js";
import { reportLinks, reportScreen } from "./views/reports.js";
import { ruleScreen, rulesScreen } from "./views/rules.js";
import { settingsLinks, settingsScreen } from "./views/settings.js";
import { tagsScreen } from "./views/tags.js";

const TICK = 1_000;
const STATUS_INTERVAL = 10_000;

const NAVIGATION: { path: string; label: string; icon: Icon; keywords?: string }[] = [
  { path: "painel", label: "Painel", icon: "home", keywords: "início visão geral" },
  { path: "insights", label: "Insights", icon: "bulb", keywords: "avisos alertas" },
  { path: "relatorios", label: "Relatórios", icon: "chart" },
  { path: "tags", label: "Tags presentes", icon: "tag", keywords: "epc gtin" },
  { path: "eventos", label: "Eventos", icon: "list", keywords: "log histórico" },
  { path: "filtro", label: "Filtro de ignore", icon: "filter", keywords: "regras" },
];

const view = need("#view");
let live: Live | null = null;
let lastRefresh = 0;
let lastStatus = 0;
let refreshing = false;
let askingKey = false;
let locked = false;

function show(screen: Screen): (view: HTMLElement, params: Params) => void {
  return (target, params) => {
    if (locked) {
      showLocked();
      return;
    }
    live = null;
    target.replaceChildren();
    live = screen(target, params);
    void update(true);
  };
}

/** Uma atualização por vez. Trocar de tela durante a carga dispara outra em seguida. */
async function update(force = false): Promise<void> {
  if (refreshing || locked) {
    return;
  }

  const current = live;
  const now = Date.now();
  const due = current !== null && (force || now - lastRefresh >= current.every);
  const statusDue = now - lastStatus >= STATUS_INTERVAL;

  if (!due && !statusDue) {
    return;
  }

  refreshing = true;
  try {
    await Promise.all([due ? current.refresh() : undefined, statusDue ? updateStatus() : undefined]);
    lastRefresh = due ? now : lastRefresh;
  } catch (error) {
    lastRefresh = now;
    if (error instanceof ApiError && error.status === 401) {
      void askForKey(hasApiKey() ? "Esta chave não foi aceita. Confira e tente de novo." : "Esta instalação só abre com a chave da API.");
    } else if (error instanceof ApiError) {
      setConnection("is-danger", "Erro na plataforma", error.message);
    } else {
      setConnection("is-danger", "Sem contato", "A plataforma não respondeu. Tentando de novo.");
    }
  } finally {
    refreshing = false;
  }

  if (live !== current) {
    await update(true);
  }
}

async function updateStatus(): Promise<void> {
  lastStatus = Date.now();
  const [overview, insights] = await Promise.all([api.overview(), api.insights()]);
  const active = insights.filter(insight => insight.status === "active").length;

  need("#site").textContent = overview.site;
  need("#nav [data-route=insights] em").textContent = active > 0 ? String(active) : "";
  describeConnection(overview);
}

function describeConnection({ readers, now }: Overview): void {
  const offline = readers.filter(reader => reader.state === "offline").length;
  const detail = `Atualizado às ${time(now)}`;

  if (offline > 0) {
    setConnection("is-warn", plural(offline, "leitor fora do ar", "leitores fora do ar"), detail);
  } else {
    setConnection("is-ok", "Ao vivo", detail);
  }
}

function setConnection(state: string, label: string, detail: string): void {
  const element = need("#connection");
  need(".state-dot", element).className = `state-dot ${state}`;
  need(".live-text", element).textContent = label;
  element.title = detail;
}

async function askForKey(reason: string): Promise<void> {
  if (askingKey) {
    return;
  }
  askingKey = true;

  const key = await openDialog<string>({
    title: "Chave da API",
    body: html`<p class="dialog-text">${reason}</p>
      <div class="field"><label for="api-key">Chave</label><input id="api-key" type="password" autocomplete="current-password" /></div>
      <p class="small muted">Fica guardada só nesta aba do navegador.</p>`,
    actions: [
      { label: "Cancelar", value: null },
      { label: "Entrar", primary: true, collect: dialog => need<HTMLInputElement>("#api-key", dialog).value.trim() },
    ],
    onOpen: dialog => need("#api-key", dialog).focus(),
  });

  askingKey = false;
  locked = !key;
  if (key) {
    saveApiKey(key);
    location.reload();
  } else {
    setConnection("is-warn", "Acesso protegido", "Informe a chave da API para continuar.");
    showLocked();
  }
}

function showLocked(): void {
  view.replaceChildren(h("div", { class: "page" },
    empty("settings", "O painel precisa da chave da API", "Ela é a mesma de Platform:Api:Key, no arquivo de configuração.",
      button("Informar a chave", () => void askForKey("Informe a chave da API para continuar."), { class: "btn btn-primary" }))));
}

function navLink(path: string, label: string, name: Icon, counted = false): HTMLElement {
  return h("a", { href: `#/${path}`, "data-route": path },
    h("span", { class: "nav-icon" }, icon(name)), h("span", { class: "nav-label" }, label), counted && h("em", {}));
}

function commands(go: (path: string) => void): Command[] {
  const command = (group: string, path: string, label: string, name: string, keywords?: string): Command =>
    ({ group, label, icon: name, keywords, run: () => go(path) });

  return [
    ...NAVIGATION.map(item => command("Telas", `/${item.path}`, item.label,
      item.icon === "chart" ? "graph" : item.icon === "tag" ? "grid" : item.icon, item.keywords)),
    command("Ações", "/filtro/nova", "Nova regra do filtro", "plus", "ignorar tag"),
    { group: "Ações", label: "Alternar tema claro e escuro", icon: "sun", keywords: "aparência", run: toggleTheme },
    ...reportLinks.map(report => command("Relatórios", `/relatorios/${report.path}`, `Relatório: ${report.label}`, "graph")),
    ...settingsLinks.map(section => command("Configurações", `/configuracoes/${section.path}`, `Configurar: ${section.label}`, "settings", section.keywords)),
  ];
}

function toggleTheme(): void {
  applyTheme(document.documentElement.dataset["theme"] === "light" ? "dark" : "light");
}

function setup(): void {
  initAppearance();
  append(need("#nav-back"), [icon("back")]);
  append(need("#nav-forward"), [icon("forward")]);
  append(need(".cc-icon"), [icon("search")]);
  need("#quick-add").prepend(h("span", { class: "nav-icon" }, icon("plus")));
  need("#nav").append(...NAVIGATION.map(item => navLink(item.path, item.label, item.icon, item.path === "insights")));
  need("#nav-tools").append(navLink("configuracoes", "Configurações", "settings"));

  const router = createRouter(view, {
    "/": show(overviewScreen),
    "/painel": show(overviewScreen),
    "/insights": show(insightsScreen),
    "/relatorios": show(reportScreen),
    "/relatorios/:nome": show(reportScreen),
    "/tags": show(tagsScreen),
    "/eventos": show(eventsScreen),
    "/filtro": show(rulesScreen),
    "/filtro/:id": show(ruleScreen),
    "/configuracoes": show(settingsScreen),
    "/configuracoes/:secao": show(settingsScreen),
  }, { notFound: () => router.go("/painel") });

  initShell({ commands: commands(router.go) });
  if (!location.hash) {
    location.replace("#/painel");
  }
  router.start();

  window.setInterval(() => {
    if (!document.hidden) {
      void update();
    }
  }, TICK);
}

setup();
